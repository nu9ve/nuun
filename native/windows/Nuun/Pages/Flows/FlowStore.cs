using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Nuun.Core.Flows;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Core.Shell;

namespace Nuun.Pages.Flows;

/// <summary>
/// The recipe's flows and what is being changed in them (the `Model` extension of FlowEditor.swift). It outlives the page:
/// a flow keeps its unsaved changes, its undo and what part of it was in view while the app is open. The engine says what
/// each graph admits and keeps the variants; this only applies the graphs it answers.
/// </summary>
static class FlowStore
{
    public static readonly NodeSize Node = new(158, 100), Gap = new(44, 20);

    static readonly Dictionary<string, FlowEditing> edits = [];
    /// <summary>What part of each flow was in view.</summary>
    public static Dictionary<string, NodeView> Views { get; } = [];
    /// <summary>One write of the saved flows at a time.</summary>
    public static bool Saving { get; private set; }
    /// <summary>What the last write said went wrong, in words.</summary>
    public static string Error { get; set; } = "";

    /// <summary>The recipe was read, a write started or ended, or a flow changed. On the window's thread.</summary>
    public static event Action? Changed;
    static void Tell() => Changed?.Invoke();

    // ---------- The recipe ----------

    static Task? reading;

    /// <summary>Reads the recipe if this engine's was not read yet. Whoever asks while it is being read waits for the same read.</summary>
    public static Task LoadAsync(AppState state)
    {
        var calls = state.Calls;
        if (!calls.IsLive) return Task.CompletedTask;
        if (!ReferenceEquals(FlowData.ReadFrom, calls))
        {
            FlowData.ReadFrom = calls;
            FlowData.Recipe = FlowData.Conversations = FlowData.Finals = null;
            FlowData.RecipeError = null;
            FlowData.FinalsCheckedAt = null;
            reading = null;
            edits.Clear();
        }
        return FlowData.Recipe is not null ? Task.CompletedTask : (reading ??= ReloadAsync(state));
    }

    /// <summary>Again after saving a flow. A failed read keeps what was there.</summary>
    public static async Task ReloadAsync(AppState state)
    {
        var calls = state.Calls;
        try
        {
            var recipe = await calls.ReadAsync("recipe");
            if (!ReferenceEquals(FlowData.ReadFrom, calls)) return;
            FlowData.Recipe = recipe;
            FlowData.RecipeError = J.S(recipe, "flows_error") is { Length: > 0 } reason ? reason : null;
        }
        catch (EngineFailure failure)
        {
            if (FlowData.Recipe is null) FlowData.RecipeError = EngineWrites.Explain(failure);
        }
        finally { reading = null; }
        state.FlowsRead();
        Tell();
    }

    public static IReadOnlyList<JsonNode?> Flows => J.Arr(FlowData.Recipe, "flows");
    public static JsonNode? Flow(string id) => Flows.FirstOrDefault(flow => J.S(flow, "id") == id);

    /// <summary>The preset a flow comes from, with the options nobody changed.</summary>
    public static JsonNode? Preset(JsonNode? flow) => J.S(flow, "base") is { Length: > 0 } parent ? Flow(parent) ?? flow : flow;

    /// <summary>Every block a flow can have, as its preset has it: its own and the ones that can be added.</summary>
    public static IReadOnlyList<JsonNode?> Library(JsonNode? flow)
    {
        var preset = Preset(flow);
        return J.Arr(preset, "library") is { Count: > 0 } all ? all : FlowRules.Blocks(preset);
    }

    public static FlowGraph PresetGraph(JsonNode? flow) => FlowGraph.Of(Preset(flow));

    /// <summary>How a draft is connected: its own way, or the preset's.</summary>
    public static FlowGraph Graph(JsonNode? flow, FlowDraft draft) => draft.Graph ?? PresetGraph(flow);

    /// <summary>Text of the recipe in this window's language: the template's Spanish is the key.</summary>
    public static string Text(JsonNode? block, string key) => Loc.T(J.S(block, key));

    // ---------- What is being changed ----------

    public static Dictionary<string, NodePoint> Arranged(FlowGraph graph) => NodeLayout.Columns(graph.Columns, Node, Gap);

    /// <summary>The flow as it opens: its places over the automatic ones, so a block the preset gains has where to go.</summary>
    static FlowEditing Open(JsonNode? flow)
    {
        var places = Arranged(FlowGraph.Parse(J.At(flow, "own_graph")) ?? PresetGraph(flow));
        foreach (var (id, spot) in J.Obj(flow, "layout"))
            if (places.ContainsKey(id) && J.Arr(spot) is { Count: 2 } at) places[id] = new(J.D(at[0]), J.D(at[1]));
        return new(FlowDraft.Of(flow, Loc.F("{0} · mi versión", Text(Preset(flow), "title"))), places);
    }

    /// <summary>What is on screen of a flow: what was being changed, or as it is saved.</summary>
    public static FlowEditing Edit(JsonNode? flow) => edits.GetValueOrDefault(J.S(flow, "id")) ?? Open(flow);

    public static bool Unsaved(string id) => edits.TryGetValue(id, out var edit) && edit.IsDirty;

    public static void Change(AppState state, JsonNode? flow, Action<FlowEditing> change)
    {
        var id = J.S(flow, "id");
        var edit = Edit(flow);
        var before = edit.Places;
        change(edit);
        edits[id] = edit;
        if (!ReferenceEquals(edit.Places, before)) SavePlaces(state, id, edit.Places);
        Tell();
    }

    public static void Discard(JsonNode? flow)
    {
        edits.Remove(J.S(flow, "id"));
        Error = "";
        Tell();
    }

    /// <summary>
    /// The flow connected as the engine says. While it is as «Ordenar los nodos» leaves it, it stays that way; otherwise only
    /// what a new node covers moves.
    /// </summary>
    public static void Connect(AppState state, JsonNode? flow, FlowGraph graph, NodePoint? point = null)
    {
        var edit = Edit(flow);
        var places = edit.Places.ToDictionary(p => p.Key, p => p.Value);
        if (point is null && FlowEditing.Same(places, Arranged(Graph(flow, edit.Draft)), (a, b) => a == b)) places = Arranged(graph);
        else
        {
            foreach (var id in graph.Nodes.Where(node => !edit.Places.ContainsKey(node)))
            {
                var before = graph.Links.Where(l => l.To == id && places.ContainsKey(l.From)).Select(l => places[l.From]).ToList();
                var after = graph.Links.Where(l => l.From == id && places.ContainsKey(l.To)).Select(l => places[l.To]).ToList();
                var level = after.Count == 0 ? before : after;
                var place = point ?? new((before.Count == 0 ? 0 : before.Max(p => p.X)) + Node.Width + Gap.Width, level.Count == 0 ? 0 : level.Average(p => p.Y));
                places = NodeLayout.Inserting(id, place, places, Node, Gap);
            }
        }
        Change(state, flow, e => e.Connect(graph, PresetGraph(flow), places));
    }

    // ---------- Writing ----------

    static CancellationTokenSource? placing;

    static JsonObject Layout(string id, IReadOnlyDictionary<string, NodePoint> places)
    {
        var layout = new JsonObject();
        foreach (var (node, at) in places) layout[node] = new JsonArray(at.X, at.Y);
        return new() { ["id"] = id, ["layout"] = layout };
    }

    /// <summary>
    /// Where the nodes were left is only a drawing: it is kept at once, and a failure (another operation is writing) is not
    /// worth a warning, since the places stay while the app is open.
    /// </summary>
    static async void SavePlaces(AppState state, string id, IReadOnlyDictionary<string, NodePoint> places)
    {
        placing?.Cancel();
        var waiting = placing = new CancellationTokenSource();
        try
        {
            await Task.Delay(500, waiting.Token);
            await state.Calls.WriteAsync("flow_layout", Layout(id, places));
        }
        catch (Exception error) when (error is OperationCanceledException or EngineFailure) { }
    }

    static async Task WriteAsync(Func<Task> write)
    {
        if (Saving) return;
        Saving = true;
        Error = "";
        Tell();
        try { await write(); }
        catch (EngineFailure failure) { Error = FlowTexts.SaveFailure(failure); }
        finally
        {
            Saving = false;
            Tell();
        }
    }

    /// <summary>Saves the variant, and opens it if it was a preset being changed.</summary>
    public static Task SaveAsync(AppState state, JsonNode? flow) => !Edit(flow).IsDirty ? Task.CompletedTask : WriteAsync(async () =>
    {
        var opened = J.S(flow, "id");
        var edit = Edit(flow);
        var draft = edit.Draft;
        string id;
        try
        {
            id = J.S(await state.Calls.WriteAsync("flow_save", draft.Request()), "id");
            if (draft.Id is null)
            {
                try { await state.Calls.WriteAsync("flow_layout", Layout(id, edit.Places)); }
                catch (EngineFailure) { }
            }
        }
        catch (EngineFailure failure) when (failure.Code == "flow_changed")
        {
            await ReloadAsync(state);
            throw;
        }
        await ReloadAsync(state);
        // Typed while it was saving: it stays as an unsaved change of the same draft.
        if (Edit(flow).Draft.Equals(draft)) edits.Remove(opened);
        if (Views.TryGetValue(opened, out var view)) Views[id] = view;
        if (FlowsView.Selection == opened) FlowsView.Selection = id;
    });

    /// <summary>One change of the saved flows: use (`flow_activate`), delete or go back to an earlier revision.</summary>
    public static Task ActAsync(AppState state, string method, string id, int? revision = null) => WriteAsync(async () =>
    {
        var parent = J.S(Flow(id), "base");
        var parameters = new JsonObject { ["id"] = id };
        if (revision is { } earlier) parameters["revision"] = earlier;
        await state.Calls.WriteAsync(method, parameters);
        if (method != "flow_activate") edits.Remove(id);
        await ReloadAsync(state);
        if (method == "flow_delete" && FlowsView.Selection == id) FlowsView.Selection = parent;
    });

    /// <summary>Ctrl+D: the same flow under another name, saved at once as a new variant.</summary>
    public static Task DuplicateAsync(AppState state, JsonNode? flow) => WriteAsync(async () =>
    {
        var edit = Edit(flow);
        var copy = edit.Draft with { Id = null, Revision = 0, Title = Loc.F("{0} (copia)", edit.Draft.Title) };
        var id = J.S(await state.Calls.WriteAsync("flow_save", copy.Request()), "id");
        await ReloadAsync(state);
        FlowsView.Selection = id;
    });

    /// <summary>What is wrong with a draft and what its canvas can offer, as the engine sees it; null when it did not answer.</summary>
    public static async Task<FlowCheck?> CheckAsync(AppState state, FlowDraft draft, FlowGraph graph)
    {
        try { return new FlowCheck(await state.Calls.ReadAsync("flow_check", draft.Request()), graph); }
        catch (EngineFailure) { return null; }
    }

    // ---------- Trying it ----------

    static string FolderName(string path) => Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : path;

    /// <summary>What is connected now that this flow could start from.</summary>
    public static IReadOnlyList<(string Path, string Name)> Sources(AppState state, JsonNode? flow)
    {
        var kind = new FlowRules(flow).Source;
        var found = kind == "stalker" ? state.CaptureRoots.Select(root => (Path: root, Name: FolderName(root))).ToList()
            : state.Cards.Select(card => (card.Path, card.Name)).ToList();
        var current = state.Draft.Source;
        if (current.Length > 0 && state.Draft.SourceKind == kind && found.All(source => source.Path != current)) found.Insert(0, (current, FolderName(current)));
        return found;
    }

    /// <summary>The plan this draft gives with a source, without keeping it: nothing is copied nor deleted.</summary>
    public static async Task<FlowTrial> TryAsync(AppState state, FlowDraft draft, string path, string name)
    {
        var parameters = new JsonObject
        {
            ["flow"] = J.Copy(J.At(draft.Request(), "flow")), ["source"] = path, ["archive"] = state.Archive ?? "", ["work"] = state.Work ?? "",
        };
        // What the person already said of these files in Ingreso, so a DJI card does not ask again.
        if (path == state.Draft.Source)
        {
            var said = new JsonObject();
            foreach (var unit in state.Draft.Units.Where(u => u.Camera != "auto" && !u.IsSupport && !u.IsOther))
                foreach (var file in unit.Paths) said[file] = new JsonObject { ["camera"] = unit.Camera };
            parameters["assignments"] = said;
        }
        return new FlowTrial(await state.Calls.ReadAsync("flow_try", parameters), name);
    }

    /// <summary>A registered disk's name by its catalog id; null when this PC does not know it.</summary>
    public static string? Disk(AppState state, string id) => state.Volumes.FirstOrDefault(v => v.Id == id && id.Length > 0)?.Name;
}
