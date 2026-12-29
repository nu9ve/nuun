using System.Text.Json.Nodes;
using Nu9ve.Engine;
using Nuun.Core.Library;
using Nuun.Core.Localization;

namespace Nuun.Core.Suite;

/// <summary>A look as its file has it.</summary>
/// <param name="Body">The rest of it (`states` or `scene`, and what nüün does not know): kept unless the lights are taken again.</param>
public sealed record SuiteLook(string Id, string Title, string? Color, string? Transition, JsonObject Body)
{
    static readonly string[] Known = ["id", "title", "color", "transition"];

    public static SuiteLook? Read(JsonObject look)
    {
        if (J.S(look, "id") is not { Length: > 0 } id) return null;
        var body = look.DeepClone().AsObject();
        foreach (var key in Known) body.Remove(key);
        return new SuiteLook(id, Lights.Text(look, "title") ?? id, Lights.Text(look, "color"), Lights.Text(look, "transition"), body);
    }

    public JsonObject ToJson()
    {
        var look = Body.DeepClone().AsObject();
        look["id"] = Id;
        look["title"] = Title;
        if (Color is not null) look["color"] = Color;
        if (Transition is not null) look["transition"] = Transition;
        return look;
    }

    /// <summary>What its states aim at, in order; nothing for a scene.</summary>
    public IReadOnlyList<string> Targets => J.Arr(Body, "states").Select(state => J.S(state, "target")).Where(target => target.Length > 0).ToList();
    public string? Scene => Lights.Text(Body, "scene");

    public bool Same(SuiteLook other) => (Id, Title, Color, Transition) == (other.Id, other.Title, other.Color, other.Transition) && JsonNode.DeepEquals(Body, other.Body);
}

/// <summary>A group of the suite (`suite:group:…`), with lights of any brand.</summary>
public sealed record SuiteGroup(string Id, string Title, IReadOnlyList<string> Members)
{
    public bool Same(SuiteGroup other) => Id == other.Id && Title == other.Title && Members.SequenceEqual(other.Members);
}

/// <summary>What has to be asked of the agent to go from one library to another, in order.</summary>
public sealed record SuiteLightsPlan(bool WriteLooks, IReadOnlyList<SuiteGroup> SetGroups, IReadOnlyList<string> DeleteGroups,
    IReadOnlyList<string>? OrderGroups, bool WriteSelection)
{
    public bool IsEmpty => !WriteLooks && SetGroups.Count == 0 && DeleteGroups.Count == 0 && OrderGroups is null && !WriteSelection;
}

/// <summary>
/// The looks and groups every app sees, and what nüün shows of them (`SuiteLightsLibrary` on Mac): the pure part of
/// «Luces de la suite». Each edit gives another library; nothing is written here.
/// </summary>
/// <param name="Own">nüün's own looks: they can be favourites and are not edited here.</param>
/// <param name="Show">The looks of the suite nüün shows among its chosen ones.</param>
/// <param name="RecordingLook">The one the agent puts while something records: it cannot be deleted from here.</param>
public sealed record SuiteLightsLibrary(IReadOnlyList<SuiteLook> Looks, IReadOnlyList<SuiteGroup> Groups, IReadOnlyList<SuiteLook> Own,
    IReadOnlyList<string> Show, IReadOnlyList<string> Favorites, string? RecordingLook)
{
    const string GroupPrefix = "suite:group:";
    const int MaxMembers = 128;

    public static readonly SuiteLightsLibrary Empty = new([], [], [], [], [], null);

    /// <summary>From both files as the agent gave them; null is a file that is not there yet.</summary>
    public static SuiteLightsLibrary Read(JsonObject? suite, JsonObject? app) => new(
        HomeLights.LooksOf(suite).Select(look => SuiteLook.Read(look)).OfType<SuiteLook>().ToList(),
        J.Arr(suite, "groups").Where(group => J.S(group, "id").Length > 0)
            .Select(group => new SuiteGroup(J.S(group, "id"), Lights.Text(group, "title") ?? J.S(group, "id"), J.Strings(group, "members"))).ToList(),
        HomeLights.LooksOf(app).Select(look => SuiteLook.Read(look)).OfType<SuiteLook>().ToList(),
        J.Strings(app, "selection", "show"), J.Strings(app, "selection", "favorites"), Lights.Text(suite, "recording", "look"));

    public SuiteLook? Look(string? id) => Looks.FirstOrDefault(look => look.Id == id) ?? Own.FirstOrDefault(look => look.Id == id);
    public SuiteGroup? Group(string? id) => Groups.FirstOrDefault(group => group.Id == id);
    /// <summary>It is nüün's and not of the suite.</summary>
    public bool IsOwn(string id) => Looks.All(look => look.Id != id) && Own.Any(look => look.Id == id);

    public bool Same(SuiteLightsLibrary other) => SameLooks(Looks, other.Looks) && SameLooks(Own, other.Own)
        && Groups.Count == other.Groups.Count && Groups.Zip(other.Groups).All(pair => pair.First.Same(pair.Second))
        && Show.SequenceEqual(other.Show) && Favorites.SequenceEqual(other.Favorites) && RecordingLook == other.RecordingLook;

    static bool SameLooks(IReadOnlyList<SuiteLook> a, IReadOnlyList<SuiteLook> b) => a.Count == b.Count && a.Zip(b).All(pair => pair.First.Same(pair.Second));

    // ---------- Edits ----------

    public SuiteLightsLibrary AddLook(string title, JsonArray states, out string id)
    {
        id = HomeLights.LookId(title, Looks.Concat(Own).Select(look => look.Id).ToHashSet());
        return this with { Looks = [.. Looks, new SuiteLook(id, HomeLights.CleanTitle(title), null, null, new JsonObject { ["states"] = states })] };
    }

    /// <summary>A look with other states: it stops recalling a scene.</summary>
    public SuiteLightsLibrary Retake(string id, JsonArray states) => EditLook(id, look =>
    {
        var body = look.Body.DeepClone().AsObject();
        body.Remove("scene");
        body["states"] = states;
        return look with { Body = body };
    });

    public SuiteLightsLibrary EditLook(string id, Func<SuiteLook, SuiteLook> edit) =>
        this with { Looks = Looks.Select(look => look.Id == id ? edit(look) : look).ToList() };

    public SuiteLightsLibrary EditGroup(string id, Func<SuiteGroup, SuiteGroup> edit) =>
        this with { Groups = Groups.Select(group => group.Id == id ? edit(group) : group).ToList() };

    public bool CanDeleteLook(string id) => id != RecordingLook && Looks.Any(look => look.Id == id);

    /// <summary>Also out of what nüün shows, unless a look of its own has that id.</summary>
    public SuiteLightsLibrary DeleteLook(string id) => !CanDeleteLook(id) ? this : this with
    {
        Looks = Looks.Where(look => look.Id != id).ToList(),
        Show = Show.Where(shown => shown != id).ToList(),
        Favorites = Own.Any(look => look.Id == id) ? Favorites : Favorites.Where(favorite => favorite != id).ToList(),
    };

    public SuiteLightsLibrary AddGroup(string title, IReadOnlyList<string> members, out string id)
    {
        id = GroupPrefix + HomeLights.LookId(title, Groups.Select(group => group.Id.Replace(GroupPrefix, "", StringComparison.Ordinal)).ToHashSet());
        return this with { Groups = [.. Groups, new SuiteGroup(id, HomeLights.CleanTitle(title), members.Take(MaxMembers).ToList())] };
    }

    /// <summary>The looks that aim at the group: while there is one, the group stays.</summary>
    public IReadOnlyList<SuiteLook> LooksUsing(string group) => Looks.Where(look => look.Targets.Contains(group)).ToList();

    public SuiteLightsLibrary DeleteGroup(string id) =>
        LooksUsing(id).Count > 0 ? this : this with { Groups = Groups.Where(group => group.Id != id).ToList() };

    public SuiteLightsLibrary SetFavorite(string id, bool on) => this with { Favorites = Toggled(Favorites, id, on) };
    public SuiteLightsLibrary SetShown(string id, bool on) => this with { Show = Toggled(Show, id, on) };

    static List<string> Toggled(IReadOnlyList<string> ids, string id, bool on)
    {
        var rest = ids.Where(other => other != id).ToList();
        if (on) rest.Add(id);
        return rest;
    }

    public SuiteLightsLibrary MoveLook(string id, int by) => this with { Looks = Moved(Looks, look => look.Id == id, by) };
    public SuiteLightsLibrary MoveGroup(string id, int by) => this with { Groups = Moved(Groups, group => group.Id == id, by) };
    public SuiteLightsLibrary MoveFavorite(string id, int by) => this with { Favorites = Moved(Favorites, favorite => favorite == id, by) };

    static List<T> Moved<T>(IReadOnlyList<T> items, Predicate<T> which, int by)
    {
        var list = items.ToList();
        var from = list.FindIndex(which);
        var to = from + by;
        if (from < 0 || to < 0 || to >= list.Count) return list;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        return list;
    }

    /// <summary>What keeps the draft from being written, in words; null when nothing does.</summary>
    public string? Problem =>
        Groups.FirstOrDefault(group => group.Members.Count == 0) is { } empty ? Loc.F("El grupo «{0}» no tiene luces: un grupo necesita al menos una.", empty.Title)
        : Looks.Any(look => look.Title.Length == 0) || Groups.Any(group => group.Title.Length == 0) ? Loc.T("Hay un look o un grupo sin nombre.")
        : null;

    // ---------- From one to another ----------

    /// <summary>What <paramref name="draft"/> changes, a line each, in the order of the review.</summary>
    public IReadOnlyList<string> ChangesTo(SuiteLightsLibrary draft)
    {
        var lines = new List<string>();
        foreach (var look in draft.Looks)
        {
            if (Looks.FirstOrDefault(other => other.Id == look.Id) is not { } old) { lines.Add(Loc.F("Look nuevo: «{0}»", look.Title)); continue; }
            if (old.Title != look.Title) lines.Add(Loc.F("Look renombrado: «{0}» → «{1}»", old.Title, look.Title));
            if (!old.Same(look with { Title = old.Title })) lines.Add(Loc.F("Look cambiado (color, transición o luces): «{0}»", look.Title));
        }
        lines.AddRange(Looks.Where(old => draft.Looks.All(look => look.Id != old.Id)).Select(old => Loc.F("Look borrado: «{0}»", old.Title)));
        if (Reordered(Looks.Select(look => look.Id), draft.Looks.Select(look => look.Id))) lines.Add(Loc.T("Nuevo orden de los looks"));
        foreach (var group in draft.Groups)
        {
            if (Group(group.Id) is not { } old) { lines.Add(Loc.F("Grupo nuevo: «{0}», con {1} luces", group.Title, group.Members.Count)); continue; }
            if (old.Title != group.Title) lines.Add(Loc.F("Grupo renombrado: «{0}» → «{1}»", old.Title, group.Title));
            if (!old.Members.SequenceEqual(group.Members)) lines.Add(Loc.F("Luces del grupo «{0}»: ahora {1}", group.Title, group.Members.Count));
        }
        lines.AddRange(Groups.Where(old => draft.Group(old.Id) is null).Select(old => Loc.F("Grupo borrado: «{0}»", old.Title)));
        if (Reordered(Groups.Select(group => group.Id), draft.Groups.Select(group => group.Id))) lines.Add(Loc.T("Nuevo orden de los grupos"));
        string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(id => (draft.Look(id) ?? Look(id))?.Title ?? id));
        if (!Favorites.SequenceEqual(draft.Favorites))
            lines.Add(draft.Favorites.Count == 0 ? Loc.T("nüün sin favoritos") : Loc.F("Favoritos de nüün: {0}", Names(draft.Favorites)));
        if (!Show.SequenceEqual(draft.Show))
            lines.Add(draft.Show.Count == 0 ? Loc.T("nüün sin looks elegidos") : Loc.F("Elegidos de nüün: {0}", Names(draft.Show)));
        return lines;
    }

    static bool Reordered(IEnumerable<string> before, IEnumerable<string> after)
    {
        var (a, b) = (before.ToList(), after.ToList());
        return !a.Where(id => b.Contains(id)).SequenceEqual(b.Where(id => a.Contains(id)));
    }

    /// <summary>
    /// The calls to get to <paramref name="draft"/>. The looks go first: one that stops naming a group has to be gone
    /// before the group. The order is sent only when the one the agent would end with is another.
    /// </summary>
    public SuiteLightsPlan PlanTo(SuiteLightsLibrary draft)
    {
        var order = draft.Groups.Select(group => group.Id).ToList();
        var expected = Groups.Select(group => group.Id).Where(id => draft.Group(id) is not null).Concat(order.Where(id => Group(id) is null)).ToList();
        return new SuiteLightsPlan(!SameLooks(Looks, draft.Looks),
            draft.Groups.Where(group => Group(group.Id) is not { } old || !old.Same(group)).ToList(),
            Groups.Select(group => group.Id).Where(id => draft.Group(id) is null).ToList(),
            order.Count == 0 || expected.SequenceEqual(order) ? null : order,
            !Show.SequenceEqual(draft.Show) || !Favorites.SequenceEqual(draft.Favorites));
    }

    /// <summary>The suite's file with these looks; its groups, transitions and the rest stay.</summary>
    public JsonObject SuiteDocument(JsonObject? document)
    {
        var next = J.Copy(document) as JsonObject ?? HomeLights.EmptySuite();
        next["looks"] = new JsonArray(Looks.Select(look => (JsonNode?)look.ToJson()).ToArray());
        return next;
    }

    /// <summary>nüün's file with this selection; its own looks and the rest stay.</summary>
    public JsonObject AppDocument(JsonObject? document)
    {
        var next = J.Copy(document) as JsonObject ?? HomeLights.EmptyApp();
        if (next["selection"] is not JsonObject selection) next["selection"] = selection = new JsonObject();
        selection["show"] = J.Array(Show);
        selection["favorites"] = J.Array(Favorites);
        return next;
    }
}

/// <summary>
/// The editor of «Controladores › Luces de la suite»: the library as read, the draft and its saving. It reads only when
/// it is asked to, and everything is written by the agent.
/// </summary>
public sealed class SuiteLightsEditor(LightsClient? client)
{
    public event Action? Changed;

    /// <summary>What the files said when they were read; null when they were not.</summary>
    public SuiteLightsLibrary? Base { get; private set; }
    public SuiteLightsLibrary Draft { get; private set; } = SuiteLightsLibrary.Empty;
    public LightsInventory Inventory { get; private set; } = LightsInventory.Empty;
    public IReadOnlyList<LightsTransition> Transitions { get; private set; } = [];
    public bool Busy { get; private set; }
    public EngineException? Error { get; private set; }
    /// <summary>How many changes were written the last time; null when none since.</summary>
    public int? Saved { get; private set; }

    public bool IsAvailable => client?.IsAvailable == true;
    public IReadOnlyList<string> Changes => Base?.ChangesTo(Draft) ?? [];
    public IReadOnlyList<string> LitFixtures =>
        Inventory.Fixtures.Where(fixture => fixture.State.On == true && !fixture.ReadOnly).Select(fixture => fixture.Id).ToList();

    public JsonArray Capture(IReadOnlyCollection<string> fixtures) => HomeLights.Capture(Inventory, fixtures);

    public void Edit(SuiteLightsLibrary draft) { Draft = draft; Saved = null; Changed?.Invoke(); }
    public void Discard() { if (Base is not null) Edit(Base); }
    public void Dismiss() { Error = null; Changed?.Invoke(); }

    /// <summary>Reads both files and the lights; the draft starts again.</summary>
    public async Task LoadAsync()
    {
        if (client is null || Busy) return;
        Busy = true;
        Changed?.Invoke();
        try
        {
            Error = null;
            await ReadAsync(client);
        }
        catch (EngineException error) { Base = null; Error = error; }
        finally { Busy = false; Changed?.Invoke(); }
    }

    async Task ReadAsync(LightsClient agent)
    {
        Inventory = await agent.InventoryAsync();
        try { Transitions = (await agent.LooksAsync(HomeLights.App)).Transitions; }
        catch (EngineException) { Transitions = []; }
        var (suite, app) = await DocumentsAsync(agent);
        Base = Draft = SuiteLightsLibrary.Read(suite, app);
    }

    /// <summary>
    /// Writes the draft. First it reads the files again: when another app changed them meanwhile, nothing is written,
    /// they are read again and the person is told.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (client is null || Busy || Base is not { } before || Draft.Problem is not null) return false;
        var draft = Draft;
        var plan = before.PlanTo(draft);
        if (plan.IsEmpty) return true;
        var count = Changes.Count;
        Busy = true;
        Error = null;
        Changed?.Invoke();
        EngineException? failure = null;
        try
        {
            var (suite, app) = await DocumentsAsync(client);
            if (!SuiteLightsLibrary.Read(suite, app).Same(before)) throw EngineException.FromClient("changed_elsewhere", "");
            if (plan.WriteLooks) await client.WriteLibraryAsync(LightsLayer.Suite, draft.SuiteDocument(suite));
            foreach (var group in plan.SetGroups) await client.SetGroupAsync(group.Id, group.Title, group.Members);
            foreach (var id in plan.DeleteGroups) await client.DeleteGroupAsync(id);
            if (plan.OrderGroups is { } order) await client.OrderGroupsAsync(order);
            if (plan.WriteSelection) await client.WriteLibraryAsync(LightsLayer.Of(HomeLights.App), draft.AppDocument(app));
        }
        catch (EngineException error) { failure = error; }
        try { await ReadAsync(client); }
        catch (EngineException error) { Base = null; failure ??= error; }
        Saved = failure is null ? count : null;
        Error = failure;
        Busy = false;
        Changed?.Invoke();
        return failure is null;
    }

    static async Task<(JsonObject? Suite, JsonObject? App)> DocumentsAsync(LightsClient agent)
    {
        async Task<JsonObject?> Read(LightsLayer layer)
        {
            var (document, problem) = await agent.LibraryAsync(layer);
            return problem is null ? document : throw EngineException.FromClient("invalid_library", problem);
        }
        return (await Read(LightsLayer.Suite), await Read(LightsLayer.Of(HomeLights.App)));
    }
}
