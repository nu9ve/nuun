using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Nuun.Core.Flows;
using Nuun.Core.Library;
using Nuun.Core.Localization;

namespace Nuun.Core.Ingest;

/// <summary>The disks chosen in Ingreso, by their registered names.</summary>
public readonly record struct IngestDisks(string? Archive, string? Work);

/// <summary>
/// The recipe's flow one draft goes through (IngestFlowChoice.swift; docs/features/flow-editor.md, F1): the preset of what
/// is connected, or the person's variant in use. A preset leaves the controls as they always were; a variant prepares only
/// what it changes, and that is put back with the preset or the next source. Pure: the window gives it the recipe and the disks.
/// </summary>
public sealed class IngestFlow
{
    /// <summary>What a variant wrote and what was there before; null in what it did not touch.</summary>
    sealed class Before
    {
        public IngestDisks Disks;
        public bool Archive, Work, Copy, Cleanup, HadCleanup;
        public string? HadCopy;
        public Dictionary<string, (string Had, string Set)> Texts { get; } = [];
    }

    Before? before;
    /// <summary>The source, flow and revision already prepared: what the person changes afterwards is never written over.</summary>
    string applied = "";
    /// <summary>The disks this draft was using when it was set aside.</summary>
    IngestDisks? aside;

    /// <summary>The flow chosen by hand for this source; null follows the one in use for what is connected.</summary>
    public string? Chosen { get; set; }

    // ----- Which flow -----

    /// <summary>The preset for what Ingreso has open. The engine says `image` and `raw_image` for a photo.</summary>
    public static string Preset(IngestDraft draft, string family)
    {
        var media = draft.Units.Where(u => !u.IsSupport && !u.IsOther && !u.Discard).ToList();
        return FlowRules.Preset(draft.SourceKind, family, media.Select(u => u.Camera != "auto" ? u.Camera : u.DeviceCategory).ToList(),
            media.Count > 0 && media.All(u => u.Category is "image" or "raw_image"));
    }

    /// <summary>The flows that can start from this kind of source.</summary>
    public static IReadOnlyList<FlowRules> Choices(IReadOnlyList<JsonNode?> flows, string sourceKind) =>
        flows.Where(flow => J.B(flow, "plannable")).Select(flow => new FlowRules(flow)).Where(rules => rules.Source == sourceKind).ToList();

    /// <summary>The flow this source goes through; null while the recipe was not read.</summary>
    public FlowRules? Rules(IReadOnlyList<JsonNode?> flows, IReadOnlyList<FlowRules> choices, string preset)
    {
        if (Chosen is { } chosen && choices.FirstOrDefault(r => r.Id == chosen) is { } found) return found;
        var active = flows.FirstOrDefault(f => J.B(f, "active") && (J.S(f, "base") == preset || J.S(f, "id") == preset));
        return choices.FirstOrDefault(r => active is not null && r.Id == J.S(active, "id")) ?? choices.FirstOrDefault(r => r.Id == preset);
    }

    // ----- What it means for this draft -----

    /// <summary>The filter by type of the flow, while the whole batch goes to the copy for editing: a mark by hand wins.</summary>
    public static FlowFilter? Filter(FlowRules? rules, IngestDraft draft, bool sourceOnWorkDisk) =>
        draft.CopyChoice == "all" && !draft.NoWork && !sourceOnWorkDisk ? rules?.Filter : null;

    /// <summary>How many units the filter lets through, of the ones that could be copied for editing.</summary>
    public static (int Passing, int All) Passing(FlowFilter? filter, IngestDraft draft)
    {
        var all = draft.Units.Where(u => u.CanCopyForEditing).ToList();
        return (filter is null ? all.Count : all.Count(u => filter.Passes(u.Paths)), all.Count);
    }

    /// <summary>Why the flow does not start, in words: a filter nothing here passes, or the person's own rule of waiting for the editing disk.</summary>
    public static string? Blocker(FlowRules? rules, IngestDraft draft, FlowFilter? filter, bool contentLoaded, Volume? work)
    {
        if (rules is null) return null;
        var title = Title(rules);
        if (filter is not null && contentLoaded && Passing(filter, draft).Passing == 0)
            return Loc.F("El filtro de «{0}» no deja pasar nada de esta fuente: cambia de flujo o elige archivos a mano", title);
        if (!rules.WaitsForWork) return null;
        if (draft.NoWork) return Loc.F("«{0}» siempre copia para editar: elige qué copiar o cambia de flujo", title);
        return work is { Online: true } ? null
            : Loc.F("«{0}» espera el disco de edición: conecta {1}", title, work?.Name ?? Loc.T("el disco"));
    }

    /// <summary>A variant's name is the person's; a preset's comes from the recipe, whose Spanish is the key.</summary>
    public static string Title(FlowRules rules) => rules.IsVariant ? rules.Title : Loc.T(rules.Title);

    // ----- Preparing the controls, and putting them back -----

    static string Key(IngestDraft draft, FlowRules rules) => $"{draft.Source}|{rules.Id}|{rules.Revision}";

    static string? Read(IngestDraft draft, string field) => field switch
    {
        "project" => draft.Project, "profile" => draft.Profile, "country" => draft.Country, "city" => draft.City, _ => null,
    };

    static void Write(IngestDraft draft, string field, string value)
    {
        switch (field)
        {
            case "project": draft.Project = value; break;
            case "profile": draft.Profile = value; break;
            case "country": draft.Country = value; break;
            case "city": draft.City = value; break;
        }
    }

    /// <summary>
    /// Prepares the draft for its flow, once per source, flow and revision. Returns true when it did. <paramref name="disk"/>
    /// gives the registered name of a disk by its catalog id and role, or null when this PC does not have it: the usual one stays.
    /// </summary>
    public bool Prepare(IngestDraft draft, FlowRules rules, ref IngestDisks disks, bool sourceOnWorkDisk, Func<string, VolumeRole, string?> disk)
    {
        if (draft.Source.Length == 0 || applied == Key(draft, rules)) return false;
        disks = Undo(draft, disks);
        applied = Key(draft, rules);
        if (!rules.IsVariant) return true;
        var had = new Before { Disks = disks, HadCopy = draft.ChosenCopy, HadCleanup = draft.Cleanup };
        if (rules.Archive is { } archive && disk(archive, VolumeRole.Archive) is { } backup) { had.Archive = true; disks = disks with { Archive = backup }; }
        if (rules.Work is { } work && disk(work, VolumeRole.Work) is { } editing) { had.Work = true; disks = disks with { Work = editing }; }
        // A folder already on the editing disk and the Handycam keep their own way.
        var copy = !rules.CopiesForEditing ? "none" : sourceOnWorkDisk || draft.HandycamArchiveOnly ? null : rules.EditingStart;
        if (copy is not null) { had.Copy = true; draft.SetCopyChoice(copy); }
        // It only takes the cleanup away: a flow never turns one on.
        if (draft.Cleanup && (!rules.CleansCard || rules.CleanStart == false)) { had.Cleanup = true; draft.Cleanup = false; }
        foreach (var (field, value) in rules.Defaults)
        {
            if (Read(draft, field) is not { } now || field == "project" && now.Length > 0) continue;
            had.Texts[field] = (now, value);
            Write(draft, field, value);
        }
        before = had;
        return true;
    }

    /// <summary>Puts back what the variant wrote. A text the person changed afterwards stays.</summary>
    IngestDisks Undo(IngestDraft draft, IngestDisks disks)
    {
        if (before is not { } had) return disks;
        before = null;
        if (had.Copy) { if (had.HadCopy is { } copy) draft.SetCopyChoice(copy); else draft.ForgetCopyChoice(); }
        if (had.Cleanup) draft.Cleanup = had.HadCleanup && !draft.HandycamArchiveOnly;
        foreach (var (field, text) in had.Texts) if (Read(draft, field) == text.Set) Write(draft, field, text.Had);
        return Usual(had, disks);
    }

    static IngestDisks Usual(Before? had, IngestDisks disks) => had is null ? disks
        : new(had.Archive ? had.Disks.Archive : disks.Archive, had.Work ? had.Disks.Work : disks.Work);

    /// <summary>The disks to remember for the next time: never the ones only this variant uses.</summary>
    public IngestDisks Usual(IngestDisks disks) => Usual(before, disks);

    /// <summary>A text of the draft as it goes on to the next source: without what the variant wrote.</summary>
    public string Usual(IngestDraft draft, string field) =>
        Read(draft, field) is not { } now ? "" : before is { } had && had.Texts.TryGetValue(field, out var text) && text.Set == now ? text.Had : now;

    /// <summary>Another source takes this draft's place: the variant's disks do not go with it. The draft itself stays as it was.</summary>
    public IngestDisks Leave(IngestDisks disks)
    {
        aside = before is null ? null : disks;
        return Usual(disks);
    }

    /// <summary>A draft set aside comes back with its own choices, already prepared.</summary>
    public IngestDisks Resume(IngestDraft draft, FlowRules? rules, IngestDisks disks)
    {
        if (rules is not null) applied = Key(draft, rules);
        if (before is not { } had || aside is not { } own) return disks;
        aside = null;
        had.Disks = disks;
        return new(had.Archive ? own.Archive : disks.Archive, had.Work ? own.Work : disks.Work);
    }
}
