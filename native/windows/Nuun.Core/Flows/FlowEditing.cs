using System.Text.Json.Nodes;
using Nuun.Core.Library;

namespace Nuun.Core.Flows;

/// <summary>
/// A flow being edited: only what differs from its preset, as `flow_save` keeps it (NuunCore/FlowEditing.swift).
/// Nothing in it changes after it is made; an edit makes another.
/// </summary>
public sealed record FlowDraft
{
    /// <summary>Null until it is saved for the first time.</summary>
    public string? Id { get; init; }
    public string Base { get; init; } = "";
    public string Title { get; init; } = "";
    public int Revision { get; init; }
    public IReadOnlyDictionary<string, string> Defaults { get; init; } = new Dictionary<string, string>();
    /// <summary>The options the person chose, by block.</summary>
    public IReadOnlyDictionary<string, JsonObject> Blocks { get; init; } = new Dictionary<string, JsonObject>();
    /// <summary>Its own connections; null goes on connected as the preset.</summary>
    public FlowGraph? Graph { get; init; }

    /// <summary>The draft a saved variant opens with, or the one that editing a preset starts.</summary>
    public static FlowDraft Of(JsonNode? flow, string newTitle)
    {
        var rules = new FlowRules(flow);
        var blocks = new Dictionary<string, JsonObject>();
        foreach (var (id, value) in J.Obj(flow, "blocks"))
            if (value is JsonObject own) blocks[id] = own.DeepClone().AsObject();
        return new()
        {
            Id = rules.IsVariant ? rules.Id : null, Base = rules.Base, Title = rules.IsVariant ? rules.Title : newTitle, Revision = rules.Revision,
            Defaults = rules.Defaults, Blocks = blocks, Graph = FlowGraph.Parse(J.At(flow, "own_graph")),
        };
    }

    /// <summary>The parameters of `flow_save` (and, their `flow`, of `flow_check` and `flow_try`).</summary>
    public JsonObject Request()
    {
        var defaults = new JsonObject();
        foreach (var (key, value) in Defaults)
            if (value.Trim() is { Length: > 0 } clean) defaults[key] = clean;
        var blocks = new JsonObject();
        foreach (var (id, own) in Blocks) blocks[id] = own.DeepClone();
        var flow = new JsonObject { ["base"] = Base, ["title"] = Title.Trim(), ["defaults"] = defaults, ["blocks"] = blocks };
        if (Graph is not null) flow["graph"] = Graph.ToJson();
        if (Id is null) return new() { ["flow"] = flow };
        flow["id"] = Id;
        return new() { ["flow"] = flow, ["revision"] = Revision };
    }

    /// <summary>The value a block shows: the person's, or the preset's.</summary>
    public JsonNode? Value(string option, JsonNode? block) =>
        Blocks.TryGetValue(J.S(block, "id"), out var own) && own.TryGetPropertyValue(option, out var chosen) ? chosen : J.At(block, "options", option);

    public bool IsOff(JsonNode? block) => J.B(Value("off", block));

    public bool Equals(FlowDraft? other) => other is not null && Id == other.Id && Base == other.Base && Title == other.Title && Revision == other.Revision
        && Equals(Graph, other.Graph) && FlowEditing.Same(Defaults, other.Defaults, (a, b) => a == b)
        && FlowEditing.Same(Blocks, other.Blocks, (a, b) => JsonNode.DeepEquals(a, b));
    public override int GetHashCode() => HashCode.Combine(Id, Base, Title, Revision, Defaults.Count, Blocks.Count);
}

/// <summary>
/// What the canvas and its panel change, with undo. The nodes' places are here too: they undo like the rest, but they are
/// only a drawing and never make the flow «sin guardar».
/// </summary>
public sealed class FlowEditing(FlowDraft draft, IReadOnlyDictionary<string, NodePoint> places)
{
    sealed record State(FlowDraft Draft, IReadOnlyDictionary<string, NodePoint> Places);

    const int Limit = 100;
    readonly List<State> past = [];
    readonly List<State> future = [];
    State state = new(draft, places);
    /// <summary>The field being typed in: its letters undo together.</summary>
    string? typing;

    public FlowDraft Saved { get; } = draft;
    public FlowDraft Draft => state.Draft;
    public IReadOnlyDictionary<string, NodePoint> Places => state.Places;
    public bool IsDirty => !Draft.Equals(Saved);
    public bool CanUndo => past.Count > 0;
    public bool CanRedo => future.Count > 0;

    void Change(State next, string? field = null)
    {
        if (next.Draft.Equals(state.Draft) && Same(next.Places, state.Places, (a, b) => a == b)) return;
        if (field is null || field != typing)
        {
            past.Add(state);
            if (past.Count > Limit) past.RemoveAt(0);
        }
        typing = field;
        future.Clear();
        state = next;
    }

    void Change(FlowDraft next, string? field = null) => Change(state with { Draft = next }, field);

    public void Undo() => Step(past, future);
    public void Redo() => Step(future, past);

    void Step(List<State> from, List<State> to)
    {
        if (from.Count == 0) return;
        to.Add(state);
        state = from[^1];
        from.RemoveAt(from.Count - 1);
        typing = null;
    }

    /// <summary><paramref name="preset"/> is the block without the person's changes: going back to its value keeps nothing.</summary>
    public void Set(string option, JsonNode? value, JsonNode? preset)
    {
        var id = J.S(preset, "id");
        var own = Draft.Blocks.TryGetValue(id, out var before) ? before.DeepClone().AsObject() : new JsonObject();
        if (JsonNode.DeepEquals(value, J.At(preset, "options", option))) own.Remove(option);
        else own[option] = value?.DeepClone();
        var blocks = Draft.Blocks.ToDictionary(b => b.Key, b => b.Value);
        if (own.Count == 0) blocks.Remove(id);
        else blocks[id] = own;
        Change(Draft with { Blocks = blocks });
    }

    /// <summary>
    /// The flow connected another way, with its nodes' places. It keeps nothing when it ends as the <paramref name="preset"/>;
    /// a node that goes takes its options with it.
    /// </summary>
    public void Connect(FlowGraph graph, FlowGraph preset, IReadOnlyDictionary<string, NodePoint> places)
    {
        var next = Draft with
        {
            Graph = graph.Equals(preset) ? null : graph,
            Blocks = Draft.Blocks.Where(b => graph.Nodes.Contains(b.Key)).ToDictionary(b => b.Key, b => b.Value),
        };
        Change(new State(next, places.Where(p => graph.Nodes.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value)));
    }

    /// <summary>A block as its preset has it.</summary>
    public void Restore(string block) => Change(Draft with { Blocks = Draft.Blocks.Where(b => b.Key != block).ToDictionary(b => b.Key, b => b.Value) });

    public void Rename(string title) => Change(Draft with { Title = title }, "title");

    public void SetDefault(string key, string value)
    {
        var defaults = Draft.Defaults.ToDictionary(d => d.Key, d => d.Value);
        if (value.Length == 0) defaults.Remove(key);
        else defaults[key] = value;
        Change(Draft with { Defaults = defaults }, "default." + key);
    }

    public void Place(IReadOnlyDictionary<string, NodePoint> places) => Change(state with { Places = places });

    public static bool Same<T>(IReadOnlyDictionary<string, T> a, IReadOnlyDictionary<string, T> b, Func<T, T, bool> same) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var other) && same(pair.Value, other));
}
