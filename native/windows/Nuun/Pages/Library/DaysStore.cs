using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Nuun.Core.Library;

namespace Nuun.Pages.Library;

/// <summary>
/// The state of Jornadas (DaysStore in DaysView.swift): what `days` answered, the outing and the blocks in view, and what
/// can be taken back. One per window, so the place survives a change of page.
/// </summary>
sealed class DaysStore
{
    public DaysAnswer Page { get; private set; } = DaysAnswer.Empty;
    public bool WaitingOnly { get; private set; }
    public string Project { get; private set; } = "";
    public HashSet<string> Picked { get; private set; } = [];
    public bool Loading { get; private set; }
    public bool Loaded { get; private set; }
    /// <summary>The last read failed, and nothing was read before.</summary>
    public bool Failed { get; private set; }
    /// <summary>This engine does not have the function.</summary>
    public bool Unsupported { get; private set; }
    public bool Busy { get; private set; }
    public string Status { get; set; } = "";
    public List<DayAssignment> Assignments { get; } = [];
    public Dictionary<string, string> Previews { get; } = [];

    /// <summary>The asset another page asked to see here (Lo dicho); the next read finds its outing, once.</summary>
    public string? Target { get; set; }

    /// <summary>Raised after a read, a write or a choice: the view draws what changed.</summary>
    public event Action? Changed;

    /// <summary>Assets already asked for, found or not: a disconnected disk is not asked again for each click.</summary>
    readonly HashSet<string> asked = [];
    readonly HashSet<string> answered = [];
    string? outingId;
    string? far;
    string answer = "";
    string revision = "";
    int reads;

    public void Notify() => Changed?.Invoke();

    public IReadOnlyList<DayOuting> Shown => Page.Shown(WaitingOnly, Project);
    public DayOuting? Outing
    {
        get
        {
            var shown = Shown;
            return shown.FirstOrDefault(outing => outing.Id == outingId) ?? shown.FirstOrDefault();
        }
    }
    public IReadOnlyList<DayBlock> Blocks => Outing?.Blocks.Where(block => Picked.Contains(block.Id)).ToList() ?? [];

    // ----- Reading -----

    /// <summary>What changes the answer of `days` from this window; a new value is a reason to read again (Mac `daysRevision`).</summary>
    static string Revision(AppState state)
    {
        var captures = state.PendingCaptures.Select(c => J.S(c, "session_id") + "=" + J.S(c, "tag", "name"));
        var jobs = state.Snapshot.Jobs.Select(job => job.Id + "=" + job.State);
        var card = DaysText.Card(state.Draft, state.Archive)?.ToJsonString() ?? "";
        return string.Join("|", captures) + "\n" + string.Join("|", jobs) + "\n" + card;
    }

    /// <summary>Reads only if something this window knows about changed since the last time.</summary>
    public Task FollowAsync(AppState state) => Busy || revision == Revision(state) ? Task.CompletedTask : LoadAsync(state);

    /// <summary>Only the newest read lands, so a slow one never covers a later one.</summary>
    public async Task LoadAsync(AppState state)
    {
        if (!state.Calls.IsLive) return;
        var ticket = ++reads;
        revision = Revision(state);
        Loading = true;
        Notify();
        try
        {
            var parameters = new JsonObject { ["override"] = state.Snapshot.Integrations.CaptureOverride };
            if (DaysText.Card(state.Draft, state.Archive) is { } card) parameters["card"] = card;
            var data = await state.Calls.ReadAsync("days", parameters);
            if (ticket != reads) return;
            var text = data?.ToJsonString() ?? "";
            if (text != answer || !Loaded)
            {
                var before = Outing;
                answer = text;
                Page = new DaysAnswer(data);
                Follow(before);
            }
            ShowTarget();
            Loaded = true;
            Failed = Unsupported = false;
        }
        catch (EngineFailure failure)
        {
            if (ticket != reads) return;
            Unsupported = !Loaded && failure.Code is ("unknown_method" or "not_ported");
            Failed = !Loaded;
            Status = Explain(failure);
        }
        finally { if (ticket == reads) Loading = false; }
        Notify();
    }

    static string Explain(EngineFailure failure) => DaysText.Explain(failure.Code) ?? EngineWrites.Explain(failure);

    void Follow(DayOuting? before)
    {
        outingId = DaysAnswer.Following(before, Shown)?.Id;
        Picked.IntersectWith(Outing?.Blocks.Select(block => block.Id) ?? []);
    }

    void ShowTarget()
    {
        if (Target is not { } id) return;
        Target = null;
        if (Page.Outings.FirstOrDefault(outing => outing.Blocks.Any(block => block.Assets.Contains(id))) is not { } outing) return;
        // What was asked for wins over the filters that would hide it.
        if (!Shown.Contains(outing)) { WaitingOnly = false; Project = ""; }
        outingId = far = outing.Id;
        Picked = outing.Blocks.Where(block => block.Assets.Contains(id)).Select(block => block.Id).ToHashSet();
    }

    /// <summary>The outing the list has to bring into view, once.</summary>
    public string? TakeFar()
    {
        var id = far;
        far = null;
        return id;
    }

    // ----- Choosing -----

    public void Filter(bool waitingOnly, string project)
    {
        var before = Outing;
        WaitingOnly = waitingOnly;
        Project = project;
        Follow(before);
        Notify();
    }

    public void Show(DayOuting outing)
    {
        if (outing.Id == Outing?.Id) return;
        outingId = outing.Id;
        Picked.Clear();
        Notify();
    }

    public void Pick(DayBlock block, bool adding)
    {
        if (!adding) Picked = [block.Id];
        else if (!Picked.Remove(block.Id)) Picked.Add(block.Id);
        Notify();
    }

    public void PickWaiting()
    {
        Picked = Outing?.Blocks.Where(block => block.Waiting).Select(block => block.Id).ToHashSet() ?? [];
        Notify();
    }

    public void PickNone()
    {
        if (Picked.Count == 0) return;
        Picked.Clear();
        Notify();
    }

    // ----- Assigning -----

    /// <summary>
    /// Gives a project to what is not backed up in <paramref name="blocks"/>: a devyat session's tag, nüün's annotation of a
    /// note, or the clips of the card as Ingreso has them. What was written before a failure can be taken back.
    /// </summary>
    public async Task AssignAsync(AppState state, string name, string country, IReadOnlyList<DayBlock> blocks)
    {
        var open = blocks.Where(block => block.Assignable).ToList();
        if (Busy || open.Count == 0 || !state.Calls.IsLive) return;
        // What was typed, else what Ingreso remembers, else where the rest of this outing was recorded.
        var place = new[] { country, state.Draft.Country }.Concat(Outing?.Blocks.Select(block => block.Country) ?? [])
            .FirstOrDefault(value => value.Length > 0) ?? "";
        Busy = true;
        Status = "";
        Notify();
        DayAssignment? done = null;
        try
        {
            // The name as it is saved, the same one for the three kinds.
            var project = J.S(await state.Calls.ReadAsync("project_preview", new JsonObject { ["name"] = name }), "name");
            done = new DayAssignment(project);
            var sessions = open.SelectMany(block => block.Sessions).ToList();
            if (sessions.Count > 0)
            {
                var saved = await state.Calls.WriteAsync("save_capture_tags", new JsonObject
                {
                    ["session_ids"] = J.Array(sessions.Select(session => J.S(session, "session_id"))), ["project"] = project,
                    ["country"] = place,
                });
                done.Remember(sessions, saved);
            }
            var clips = open.SelectMany(block => block.Units).ToHashSet();
            if (clips.Count > 0 && !state.Busy)
            {
                done.Units.AddRange(state.Draft.Units.Where(unit => clips.Contains(unit.Id)).Select(unit => (unit.Id, unit.Project)));
                state.SetProject(clips, project);
            }
            foreach (var note in open.SelectMany(block => block.Notes).OfType<JsonNode>())
            {
                var answer = await state.Calls.WriteAsync("items_annotate", new JsonObject
                {
                    ["target"] = J.Copy(note), ["set"] = new JsonObject { ["project"] = project },
                });
                done.Notes.Add((note, J.Copy(J.At(answer, "before"))));
            }
        }
        catch (EngineFailure failure) { Status = Explain(failure); }
        if (done is { IsEmpty: false }) Assignments.Add(done);
        Busy = false;
        await LoadAsync(state);
    }

    /// <summary>Takes the last assignment back exactly as it was. A session named again since then stays, and says so.</summary>
    public async Task UndoAsync(AppState state)
    {
        if (Busy || Assignments.Count == 0 || !state.Calls.IsLive) return;
        var last = Assignments[^1];
        Busy = true;
        Status = "";
        Notify();
        try
        {
            // What did come back leaves the list, so it is not taken back twice.
            if (last.Tags.Count > 0)
            {
                await state.Calls.WriteAsync("capture_tags_restore", last.RestoreTags());
                last.Tags.Clear();
            }
            while (last.Notes.Count > 0)
            {
                var (target, before) = last.Notes[^1];
                await state.Calls.WriteAsync("items_annotate", new JsonObject
                {
                    ["target"] = J.Copy(target), ["set"] = J.Copy(before), ["replace"] = true,
                });
                last.Notes.RemoveAt(last.Notes.Count - 1);
            }
            foreach (var (project, ids) in last.RestoreUnits(state.Draft.Units)) state.SetProject(ids, project);
            Assignments.Remove(last);
        }
        catch (EngineFailure failure)
        {
            Status = Explain(failure);
            if (failure.Code == "tag_changed") last.Tags.Clear();
            if (last.IsEmpty) Assignments.Remove(last);
        }
        Busy = false;
        await LoadAsync(state);
    }

    // ----- A few pictures -----

    public IReadOnlyList<string> Samples => DaysText.Samples(Blocks);

    /// <summary>Everything in view was asked for and answered: what has no picture is on a disk that is not here.</summary>
    public bool PreviewsKnown => Samples.All(answered.Contains);

    public async Task LoadPreviewsAsync(AppState state, IReadOnlyList<string> ids)
    {
        var missing = ids.Where(asked.Add).ToList();
        if (missing.Count == 0 || !state.Calls.IsLive) return;
        try
        {
            foreach (var row in J.Arr(await state.Calls.ReadAsync("day_previews", new JsonObject { ["assets"] = J.Array(missing) })))
                // The engine joins the disk's root and the catalog's «/»: Windows opens it with its own separator.
                if (J.S(row, "path") is { Length: > 0 } path) Previews[J.S(row, "asset_id")] = path.Replace('/', '\\');
            answered.UnionWith(missing);
        }
        catch (EngineFailure) { asked.ExceptWith(missing); return; }
        Notify();
    }

    /// <summary>A disk came or went: what had no picture may have one now.</summary>
    public void ForgetMissingPreviews()
    {
        asked.RemoveWhere(id => !Previews.ContainsKey(id));
        answered.RemoveWhere(id => !Previews.ContainsKey(id));
    }
}
