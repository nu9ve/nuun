using System.Text.Json.Nodes;
using Nuun.Core.Library;

namespace Nuun.Core.Flows;

/// <summary>
/// A flow as nodes and connections (docs/features/flow-editor.md, F3; NuunCore/FlowGraph.swift). The order of either says
/// nothing: two graphs with the same connections are the same.
/// </summary>
public sealed class FlowGraph(IEnumerable<string> nodes, IEnumerable<NodeLink> links) : IEquatable<FlowGraph>
{
    public IReadOnlyList<string> Nodes { get; } = nodes.ToList();
    public IReadOnlyList<NodeLink> Links { get; } = links.ToList();

    /// <summary>`{"nodes": [id], "edges": [[from, to]]}`; null for anything else.</summary>
    public static FlowGraph? Parse(JsonNode? value) => J.Strings(value, "nodes") is { Count: > 0 } nodes ? new(nodes, Edges(value)) : null;

    internal static IEnumerable<NodeLink> Edges(JsonNode? value) =>
        J.Arr(value, "edges").Select(edge => J.Arr(edge)).Where(edge => edge.Count == 2).Select(edge => new NodeLink(J.S(edge[0]), J.S(edge[1])));

    /// <summary>What a flow declares by stages: each one goes to everything in the next.</summary>
    public static FlowGraph FromStages(IReadOnlyList<IReadOnlyList<string>> stages) =>
        new(stages.SelectMany(stage => stage), stages.Zip(stages.Skip(1)).SelectMany(pair => pair.First.SelectMany(from => pair.Second.Select(to => new NodeLink(from, to)))));

    /// <summary>The graph the recipe declares for a flow, or the one its stages say.</summary>
    public static FlowGraph Of(JsonNode? flow) => Parse(J.At(flow, "graph"))
        ?? FromStages(J.Arr(flow, "stages").Select(stage => (IReadOnlyList<string>)J.Arr(stage).Select(block => J.S(block, "id")).ToList()).ToList());

    public JsonObject ToJson() => new()
    {
        ["nodes"] = J.Array(Nodes),
        ["edges"] = new JsonArray(Links.Select(link => (JsonNode?)J.Array([link.From, link.To])).ToArray()),
    };

    public FlowGraph Without(NodeLink link) => new(Nodes, Links.Where(l => l != link));
    public FlowGraph With(NodeLink link) => Links.Contains(link) ? this : new(Nodes, Links.Append(link));
    public IReadOnlyList<IReadOnlyList<string>> Columns => NodeLayout.Stages(Nodes, Links);

    public bool Equals(FlowGraph? other) => other is not null && Nodes.ToHashSet().SetEquals(other.Nodes) && Links.ToHashSet().SetEquals(other.Links);
    public override bool Equals(object? obj) => Equals(obj as FlowGraph);
    public override int GetHashCode() => HashCode.Combine(Nodes.Distinct().Count(), Links.Distinct().Count());
}

/// <summary>A problem of a draft: the step it is on (empty for the whole flow), the other one when there is one, and the graph without it.</summary>
public sealed record FlowProblem(string Block, string Code, string Other, FlowGraph? Fix);

/// <summary>A step the canvas may add: in the middle of a connection (both ends), after a step (only <c>From</c>) or where it goes by itself.</summary>
public sealed record FlowAddition(string Node, string? From, string? To, FlowGraph Graph);

/// <summary>
/// What the engine says of a draft (`flow_check`): its problems, and what its canvas can offer. It is only good for the
/// graph it was asked for.
/// </summary>
public sealed class FlowCheck
{
    public FlowGraph Graph { get; }
    public IReadOnlyList<FlowProblem> Problems { get; }
    public IReadOnlyDictionary<string, IReadOnlySet<string>> Targets { get; }
    public IReadOnlyList<FlowAddition> Additions { get; }
    public IReadOnlyDictionary<string, FlowGraph> Removals { get; }

    public FlowCheck(JsonNode? answer, FlowGraph graph)
    {
        Graph = graph;
        Problems = J.Arr(answer, "problems").Select(p => new FlowProblem(J.S(p, "block"), J.S(p, "code"), J.S(p, "other"), FlowGraph.Parse(J.At(p, "fix")))).ToList();
        Targets = J.Obj(answer, "targets").ToDictionary(t => t.Key, t => (IReadOnlySet<string>)J.Strings(t.Value).ToHashSet());
        static string? End(JsonNode? item, string key) => J.S(item, key) is { Length: > 0 } id ? id : null;
        var additions = new List<FlowAddition>();
        foreach (var item in J.Arr(answer, "additions"))
            if (FlowGraph.Parse(J.At(item, "graph")) is { } made) additions.Add(new(J.S(item, "node"), End(item, "from"), End(item, "to"), made));
        Additions = additions;
        var removals = new Dictionary<string, FlowGraph>();
        foreach (var (id, value) in J.Obj(answer, "removals"))
            if (FlowGraph.Parse(value) is { } left) removals[id] = left;
        Removals = removals;
    }

    public FlowAddition? Addition(string node, string? from, string? to) => Additions.FirstOrDefault(a => a.Node == node && a.From == from && a.To == to);
}

/// <summary>What a flow lets through to the copy for editing; <c>Photos</c> is `both`, `jpg` or `raw`. The backup never has one.</summary>
public sealed class FlowFilter(IEnumerable<string> kinds, string photos)
{
    public IReadOnlySet<string> Kinds { get; } = kinds.ToHashSet();
    public string Photos { get; } = photos;

    internal static FlowFilter Of(JsonNode? options) => new(new[] { "video", "photo", "audio" }.Where(kind => J.B(options, kind)), J.S(options, "photos"));

    public bool PassesAll => Kinds.Count == 3 && Photos == "both";

    static readonly Dictionary<string, string[]> Suffixes = new()
    {
        ["video"] = ["mov", "mp4", "mpg", "mts", "insv"], ["image"] = ["png", "jpg", "jpeg", "gif", "heic", "insp"],
        ["raw"] = ["cr2", "cr3", "nef", "arw", "dng"], ["audio"] = ["wav", "mp3", "caf", "flac", "aif", "aiff"],
    };

    /// <summary>Whether something of this unit reaches the copy for editing. The plan decides again, file by file.</summary>
    public bool Passes(IEnumerable<string> paths) => paths.Any(path =>
    {
        var suffix = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        return Suffixes.FirstOrDefault(kind => kind.Value.Contains(suffix)).Key switch
        {
            "video" => Kinds.Contains("video"),
            "audio" => Kinds.Contains("audio"),
            "image" => Kinds.Contains("photo") && Photos != "raw",
            "raw" => Kinds.Contains("photo") && Photos != "jpg",
            _ => false,
        };
    });
}

/// <summary>One way through the flow in a trial: a kind of file, with or without its copy for editing.</summary>
public sealed record FlowTrialGroup(string Kind, bool Work, int Files, double Bytes, JsonNode? Example, IReadOnlySet<string> Nodes, IReadOnlySet<NodeLink> Links, bool Stopped)
{
    public string Id => Kind + (Work ? "+" : "");
}

/// <summary>What «Probar» found (`flow_try`): the way of each group of files through the flow.</summary>
public sealed class FlowTrial
{
    public string Source { get; }
    public IReadOnlyList<FlowTrialGroup> Groups { get; }
    public int Files { get; }
    public double Bytes { get; }
    public int Retained { get; }
    public bool Pending { get; }

    public FlowTrial(JsonNode? answer, string source)
    {
        Source = source;
        Groups = J.Arr(answer, "groups").Select(group => new FlowTrialGroup(J.S(group, "kind"), J.B(group, "work"), J.I(group, "files"), J.D(group, "bytes"),
            J.At(group, "example"), J.Strings(group, "nodes").ToHashSet(), FlowGraph.Edges(group).ToHashSet(), J.S(group, "stopped").Length > 0)).ToList();
        Files = J.I(answer, "files");
        Bytes = J.D(answer, "bytes");
        Retained = J.I(answer, "retained");
        Pending = J.B(answer, "pending");
    }
}
