using System.Text.Json.Nodes;
using Nuun.Core.Library;

namespace Nuun.Core.Flows;

/// <summary>
/// What a flow of the recipe (a preset or a person's variant, as the `recipe` read gives it) means for Ingreso
/// (NuunCore/FlowRules.swift). The engine validates the variant and builds the plan; this only prepares the controls so
/// both say the same.
/// </summary>
public sealed class FlowRules
{
    public string Id { get; }
    /// <summary>The preset it comes from; its own id for a preset.</summary>
    public string Base { get; }
    public string Title { get; }
    public bool IsVariant { get; }
    public int Revision { get; }
    /// <summary>`card` or `stalker`: the source it starts from.</summary>
    public string Source { get; }
    /// <summary>The catalog id of its backup disk, when the variant fixes one.</summary>
    public string? Archive { get; }
    public string? Work { get; }
    /// <summary>It has a copy for editing.</summary>
    public bool CopiesForEditing { get; }
    /// <summary>`all`, `some` or `none`, only when the variant says so.</summary>
    public string? EditingStart { get; }
    /// <summary>It does not start without its editing copy.</summary>
    public bool WaitsForWork { get; }
    /// <summary>It offers to clean the card after verifying.</summary>
    public bool CleansCard { get; }
    /// <summary>Whether the cleanup arrives checked, only when the variant says so.</summary>
    public bool? CleanStart { get; }
    public IReadOnlyDictionary<string, string> Defaults { get; }
    /// <summary>What reaches the copy for editing, when the flow filters it.</summary>
    public FlowFilter? Filter { get; }

    public FlowRules(JsonNode? flow)
    {
        Id = J.S(flow, "id");
        var parent = J.S(flow, "base");
        IsVariant = parent.Length > 0;
        Base = IsVariant ? parent : Id;
        Title = J.S(flow, "title");
        Revision = J.I(flow, "revision");
        var blocks = Blocks(flow);
        Source = J.S(blocks.FirstOrDefault(), "id");
        var live = blocks.Where(b => !J.B(b, "off")).ToList();
        var copies = live.Where(b => J.S(b, "kind") == "copy").ToList();
        var backup = copies.FirstOrDefault(b => J.S(b, "disk") == "archive");
        var editing = copies.FirstOrDefault(b => J.S(b, "disk") != "archive");
        var clean = live.FirstOrDefault(b => J.S(b, "id") == "clean_card");
        var type = live.FirstOrDefault(b => J.S(b, "id") == "type");
        Archive = Text(J.At(backup, "options", "volume"));
        Work = Text(J.At(editing, "options", "volume"));
        CopiesForEditing = editing is not null;
        EditingStart = editing is null ? null : Text(J.At(flow, "blocks", J.S(editing, "id"), "start"));
        WaitsForWork = J.S(editing, "options", "absent") == "wait";
        CleansCard = clean is not null;
        CleanStart = clean is null ? null : J.OptionalBool(flow, "blocks", "clean_card", "start");
        var filter = type is null ? null : FlowFilter.Of(J.At(type, "options"));
        Filter = editing is null || filter is null || filter.PassesAll ? null : filter;
        Defaults = J.Obj(flow, "defaults").Select(d => (d.Key, Value: J.S(d.Value))).Where(d => d.Value.Length > 0).ToDictionary(d => d.Key, d => d.Value);
    }

    static string? Text(JsonNode? value) => J.S(value) is { Length: > 0 } text ? text : null;

    public static IReadOnlyList<JsonNode?> Blocks(JsonNode? flow) => J.Arr(flow, "stages").SelectMany(stage => J.Arr(stage)).ToList();

    /// <summary>The preset a source starts with, by what was found in it. Photos and drone only when everything is that.</summary>
    public static string Preset(string sourceKind, string family, IReadOnlyCollection<string> cameras, bool photosOnly)
    {
        if (sourceKind == "stalker") return "stalker";
        if (family == "h6") return "audio";
        if (cameras.Count > 0 && cameras.All(camera => camera == "dji-drone")) return "drone";
        return photosOnly ? "photos" : "camera";
    }

    /// <summary>The choices of Ingreso as a request for `plan` through this flow (`flow_plan` in the engine).</summary>
    public static JsonObject Request(string flow, bool archiveOnly, bool skipWork, bool deferWork, string? work, bool? clean)
    {
        var values = new JsonObject { ["flow"] = flow };
        // Pending without a disk chosen is the engine's to refuse, never a copy dropped in silence.
        var pending = archiveOnly && !skipWork && deferWork;
        if (archiveOnly) values["confirm_archive_only"] = true;
        if (pending) values["work_decision"] = "pending";
        // Explicit: without it a variant would fill in its own disk.
        values["work"] = !string.IsNullOrEmpty(work) && (!archiveOnly || pending) ? JsonValue.Create(work) : null;
        if (clean is { } wanted) values["clean"] = wanted;
        return values;
    }
}
