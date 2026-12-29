using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Nuun.Core.Flows;
using Nuun.Core.Ingest;
using Nuun.Core.Library;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>The flows the tests share. Nothing in them is anyone's.</summary>
static class FlowSamples
{
    public static JsonNode Json(string text) => JsonNode.Parse(text)!;

    /// <summary>Parsed each time: test classes run at once.</summary>
    public static JsonNode Camera => Json("""
        {"id": "camera", "title": "Video de cámara", "plannable": true, "active": true, "stages": [
          [{"id": "card", "kind": "source"}], [{"id": "assign", "kind": "action"}],
          [{"id": "archive", "kind": "copy", "disk": "archive", "off": false, "options": {"volume": null}},
           {"id": "work", "kind": "copy", "disk": "work", "off": false, "options": {"volume": null, "off": false, "start": "all", "absent": "defer"}}],
          [{"id": "clean_card", "kind": "exit", "off": false, "options": {"off": false, "start": true}}]]}
        """);

    /// <summary>A variant of the camera's flow with its own disks, texts and rules; <paramref name="type"/> puts a filter before the copy for editing.</summary>
    public static JsonNode Variant(string id = "v-1", string absent = "defer", string start = "some", string type = "", bool clean = false)
    {
        var filter = type.Length == 0 ? "" : """, {"id": "type", "kind": "filter", "options": TYPE}""".Replace("TYPE", type, StringComparison.Ordinal);
        return Json("""
            {"id": "ID", "base": "camera", "title": "Bodas", "plannable": true, "active": false, "revision": 3,
             "defaults": {"project": "boda", "country": "mx", "city": ""},
             "blocks": {"work": {"start": "START", "absent": "ABSENT"}, "clean_card": {"off": OFF}},
             "stages": [[{"id": "card", "kind": "source"}],
              [{"id": "archive", "kind": "copy", "disk": "archive", "options": {"volume": "a-id"}} FILTER,
               {"id": "work", "kind": "copy", "disk": "work", "options": {"volume": "w-id", "off": false, "start": "START", "absent": "ABSENT"}}],
              [{"id": "clean_card", "kind": "exit", "off": OFF, "options": {"off": OFF, "start": true}}]]}
            """.Replace("ID", id, StringComparison.Ordinal).Replace("START", start, StringComparison.Ordinal).Replace("ABSENT", absent, StringComparison.Ordinal)
               .Replace("OFF", clean ? "false" : "true", StringComparison.Ordinal).Replace("FILTER", filter, StringComparison.Ordinal));
    }

    public static JsonNode? Work => J.Arr(J.Arr(Camera, "stages")[2])[1];
    public static JsonNode? Clean => J.Arr(J.Arr(Camera, "stages")[3])[0];

    public static bool Same(IReadOnlyDictionary<string, NodePoint> places, params (string Id, NodePoint At)[] expected) =>
        FlowEditing.Same(places, expected.ToDictionary(e => e.Id, e => e.At), (a, b) => a == b);
}

/// <summary>What a flow means for Ingreso (FlowRulesTests of the Mac).</summary>
public class FlowRulesTests
{
    [Fact]
    public void APresetChangesNothingInIngest()
    {
        var rules = new FlowRules(FlowSamples.Camera);
        Assert.False(rules.IsVariant);
        Assert.Equal(("camera", "card"), (rules.Base, rules.Source));
        Assert.Null(rules.Archive);
        Assert.Null(rules.Work);
        Assert.Null(rules.EditingStart);
        Assert.Null(rules.CleanStart);
        Assert.True(rules.CopiesForEditing);
        Assert.True(rules.CleansCard);
        Assert.False(rules.WaitsForWork);
        Assert.Empty(rules.Defaults);
    }

    [Fact]
    public void AVariantSaysOnlyWhatItChanges()
    {
        var rules = new FlowRules(FlowSamples.Variant(absent: "wait"));
        Assert.True(rules.IsVariant);
        Assert.Equal(("camera", 3), (rules.Base, rules.Revision));
        Assert.Equal(("a-id", "w-id"), (rules.Archive, rules.Work));
        Assert.Equal("some", rules.EditingStart);
        Assert.True(rules.WaitsForWork);
        Assert.False(rules.CleansCard);
        Assert.Null(rules.CleanStart);
        // An empty default is no default.
        Assert.Equal(["country", "project"], rules.Defaults.Keys.Order());
    }

    [Fact]
    public void TheSourceSaysItsPreset()
    {
        static string Preset(string kind = "card", string family = "", string[]? cameras = null, bool photos = false) =>
            FlowRules.Preset(kind, family, cameras ?? [], photos);
        Assert.Equal("stalker", Preset("stalker"));
        Assert.Equal("audio", Preset("card", "h6"));
        Assert.Equal("drone", Preset("card", "dji", ["dji-drone", "dji-drone"], photos: true));
        Assert.Equal("camera", Preset("card", "dji", ["dji-drone", "dji-action"]));
        Assert.Equal("photos", Preset("card", "canon", ["canon"], photos: true));
        Assert.Equal("camera", Preset());
    }

    [Fact]
    public void TheRequestNamesTheFlowAndNeverLeavesTheWorkDiskToIt()
    {
        var both = FlowRules.Request("camera", archiveOnly: false, skipWork: false, deferWork: true, work: "W", clean: true);
        Assert.True(JsonNode.DeepEquals(both, FlowSamples.Json("""{"flow": "camera", "work": "W", "clean": true}""")));
        var pending = FlowRules.Request("camera", archiveOnly: true, skipWork: false, deferWork: true, work: "W", clean: false);
        Assert.Equal(("W", "pending", true), (J.S(pending, "work"), J.S(pending, "work_decision"), J.B(pending, "confirm_archive_only")));
        // The null is said: without it a variant would fill in its own disk.
        var only = FlowRules.Request("stalker", archiveOnly: true, skipWork: true, deferWork: true, work: "W", clean: null);
        Assert.True(JsonNode.DeepEquals(only, FlowSamples.Json("""{"flow": "stalker", "confirm_archive_only": true, "work": null}""")));
        Assert.True(only.ContainsKey("work"));
        var skipped = FlowRules.Request("camera", archiveOnly: true, skipWork: false, deferWork: false, work: "W", clean: false);
        Assert.True(skipped.ContainsKey("work"));
        Assert.Equal("", J.S(skipped, "work"));
        Assert.False(skipped.ContainsKey("work_decision"));
    }

    [Fact]
    public void ThePlanThroughAFlowSendsOnlyWhatItsRouteTakes()
    {
        var card = new SourceCard("E:\\", "CARD", "sony", "archive_and_work", 0, 0, null);
        var through = new PlanRequest(card, " prueba ", "ARCH", null, true, null, true)
        {
            Profile = "canal", Assignments = new JsonObject { ["a.mp4"] = new JsonObject { ["camera"] = "sony" } },
            Flow = FlowRules.Request("v-1", true, true, true, "W", false),
        }.Parameters();
        // `source_kind` and `cleanup` belong to the manual route: the engine refuses them next to a flow.
        Assert.Equal(["archive", "assignments", "city", "clean", "confirm_archive_only", "country", "flow", "profile", "project", "source", "work"],
            through.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal(("prueba", "", "v-1"), (J.S(through, "project"), J.S(through, "city"), J.S(through, "flow")));
        Assert.Equal("sony", J.S(through, "assignments", "a.mp4", "camera"));
        // Without a flow nothing changed.
        var manual = new PlanRequest(card, "prueba", "ARCH", null, true, null, true).Parameters();
        Assert.Equal(("card", true, "skipped"), (J.S(manual, "source_kind"), J.B(manual, "cleanup"), J.S(manual, "work_decision")));
        Assert.False(manual.ContainsKey("flow"));
    }
}

/// <summary>A draft and its undo (FlowEditingTests of the Mac).</summary>
public class FlowEditingTests
{
    static FlowEditing Session() => new(FlowDraft.Of(FlowSamples.Camera, "Mía"), new Dictionary<string, NodePoint>());
    static Dictionary<string, NodePoint> At(string id, double x, double y) => new() { [id] = new(x, y) };

    [Fact]
    public void EditingAPresetStartsAVariantAndKeepsOnlyTheChanges()
    {
        var edit = Session();
        Assert.Null(edit.Draft.Id);
        Assert.Equal("camera", edit.Draft.Base);
        Assert.False(edit.IsDirty);
        edit.Set("off", true, FlowSamples.Work);
        Assert.True(edit.Draft.IsOff(FlowSamples.Work));
        Assert.True(edit.IsDirty);
        Assert.True(JsonNode.DeepEquals(FlowSamples.Json("""{"work": {"off": true}}"""), J.At(edit.Draft.Request(), "flow", "blocks")));
        Assert.False(edit.Draft.Request().ContainsKey("revision"));
        // Back to the preset's value: nothing left to keep.
        edit.Set("off", false, FlowSamples.Work);
        Assert.Empty(edit.Draft.Blocks);
        Assert.False(edit.IsDirty);
        Assert.Equal("all", J.S(edit.Draft.Value("start", FlowSamples.Work)));
    }

    [Fact]
    public void ASavedVariantGoesWithItsIdAndTheRevisionItWasReadWith()
    {
        var draft = FlowDraft.Of(FlowSamples.Variant(), "no se usa");
        var request = draft.Request();
        Assert.Equal(("v-1", "Bodas", 3), (J.S(request, "flow", "id"), J.S(request, "flow", "title"), J.I(request, "revision")));
        Assert.Equal(draft, FlowDraft.Of(FlowSamples.Variant(), ""));
    }

    [Fact]
    public void UndoAndRedoCoverOptionsPlacesAndWholeWords()
    {
        var edit = Session();
        edit.Set("start", false, FlowSamples.Clean);
        edit.Place(At("card", 10, 0));
        foreach (var title in new[] { "B", "Bo", "Boda" }) edit.Rename(title);
        edit.Undo();
        Assert.Equal("Mía", edit.Draft.Title);
        Assert.Equal(new NodePoint(10, 0), edit.Places["card"]);
        edit.Undo();
        Assert.Empty(edit.Places);
        Assert.False(J.OptionalBool(edit.Draft.Blocks["clean_card"], "start"));
        edit.Undo();
        Assert.False(edit.IsDirty);
        Assert.False(edit.CanUndo);
        edit.Redo();
        edit.Redo();
        edit.Redo();
        Assert.Equal("Boda", edit.Draft.Title);
        Assert.False(edit.CanRedo);
        // A new change forgets what was undone.
        edit.Undo();
        edit.SetDefault("project", "x");
        Assert.False(edit.CanRedo);
        Assert.Equal("x", Assert.Single(edit.Draft.Defaults).Value);
    }

    [Fact]
    public void ConnectingIsOneChangeAndKeepsOnlyWhatDiffers()
    {
        var preset = FlowGraph.FromStages([["card"], ["assign"], ["archive", "work"], ["clean_card"]]);
        var edit = Session();
        edit.Set("off", true, FlowSamples.Work);
        var lean = new FlowGraph(["card", "assign", "archive", "clean_card"], [new("card", "assign"), new("assign", "archive"), new("archive", "clean_card")]);
        edit.Connect(lean, preset, new Dictionary<string, NodePoint> { ["card"] = NodePoint.Zero, ["work"] = NodePoint.Zero });
        // The node that went took its options and its place.
        Assert.Equal(lean, edit.Draft.Graph);
        Assert.Empty(edit.Draft.Blocks);
        Assert.True(FlowSamples.Same(edit.Places, ("card", NodePoint.Zero)));
        Assert.Equal(3, J.Arr(edit.Draft.Request(), "flow", "graph", "edges").Count);
        edit.Undo();
        Assert.Null(edit.Draft.Graph);
        Assert.True(edit.Draft.IsOff(FlowSamples.Work));
        edit.Redo();
        // Connected as the preset again, in any order: nothing to keep.
        edit.Connect(new FlowGraph(Enumerable.Reverse(preset.Nodes), Enumerable.Reverse(preset.Links)), preset, new Dictionary<string, NodePoint>());
        Assert.Null(edit.Draft.Graph);
        Assert.False(edit.IsDirty);
        Assert.Null(J.At(edit.Draft.Request(), "flow", "graph"));
    }

    [Fact]
    public void MovingANodeIsNotAnUnsavedChange()
    {
        var edit = Session();
        edit.Place(At("card", 0, 0));
        Assert.True(edit.CanUndo);
        Assert.False(edit.IsDirty);
        edit.Place(At("card", 0, 0));
        edit.Undo();
        Assert.False(edit.CanUndo);
    }
}

/// <summary>The connections and what the engine answers of them (FlowGraphTests of the Mac).</summary>
public class FlowGraphTests
{
    [Fact]
    public void TheAnswerOfTheEngineSaysWhatTheCanvasOffers()
    {
        var graph = FlowGraph.FromStages([["card"], ["archive"]]);
        var check = new FlowCheck(FlowSamples.Json("""
            {"problems": [{"block": "clean_card", "code": "cleans_early", "other": "work", "fix": {"nodes": ["card"], "edges": []}},
                          {"block": "", "code": "no_title"}],
             "targets": {"card": ["archive"], "archive": []},
             "additions": [{"node": "type", "from": null, "to": null, "graph": {"nodes": ["card", "type"], "edges": [["card", "type"]]}},
                           {"node": "type", "from": "card", "to": "archive", "graph": {"nodes": ["card", "type"], "edges": []}}],
             "removals": {"work": {"nodes": ["card"], "edges": []}}}
            """), graph);
        Assert.Equal("work", check.Problems[0].Other);
        Assert.Equal(["card"], check.Problems[0].Fix!.Nodes);
        Assert.Null(check.Problems[1].Fix);
        Assert.Equal("archive", Assert.Single(check.Targets["card"]));
        Assert.True(check.Removals.ContainsKey("work"));
        Assert.Equal([new NodeLink("card", "type")], check.Addition("type", null, null)!.Graph.Links);
        Assert.NotNull(check.Addition("type", "card", "archive"));
        Assert.Null(check.Addition("type", "card", null));
        Assert.Null(FlowGraph.Parse(null));
        Assert.Single(J.Arr(graph.ToJson(), "edges"));
    }

    [Fact]
    public void TheFilterReadsOnlyALiveCopyForEditing()
    {
        static FlowRules Rules(string type, bool off = false) => new(FlowSamples.Json(
            """{"id": "v", "base": "camera", "stages": [[{"id": "card", "kind": "source"}], [{"id": "archive", "kind": "copy", "disk": "archive"}, {"id": "type", "kind": "filter", "options": TYPE}], [{"id": "work", "kind": "copy", "disk": "work", "off": OFF}]]}"""
                .Replace("TYPE", type, StringComparison.Ordinal).Replace("OFF", off ? "true" : "false", StringComparison.Ordinal)));
        const string Video = """{"video": true, "photo": false, "audio": false, "photos": "both"}""";
        Assert.Equal("video", Assert.Single(Rules(Video).Filter!.Kinds));
        Assert.Null(Rules(Video, off: true).Filter);
        Assert.Null(Rules("""{"video": true, "photo": true, "audio": true, "photos": "both"}""").Filter);
        Assert.Null(new FlowRules(FlowSamples.Camera).Filter);
        var raw = new FlowFilter(["photo"], "raw");
        Assert.True(raw.Passes(["A/1.JPG", "A/1.CR3"]));
        Assert.False(raw.Passes(["A/1.JPG"]));
        Assert.False(raw.Passes(["A/1.MP4"]));
        Assert.True(new FlowFilter(["photo"], "jpg").Passes(["1.jpg"]));
        Assert.True(new FlowFilter(["audio"], "both").Passes(["1.WAV"]));
    }

    [Fact]
    public void EveryProblemOfTheEngineHasItsOwnWords()
    {
        // graph.rs and variants.rs: a code without words would read as «Esta opción no se puede usar aquí».
        string[] codes = ["loose", "before_source", "out_of_order", "backup_filtered", "filters_nothing", "filter_skipped", "passes_nothing", "cleans_early",
            "after_exit", "goes_around", "missing_step", "no_title", "long_title", "waits_for_nothing", "unknown_block"];
        var said = codes.Select(code => FlowTexts.Problem(code, "X")).ToList();
        Assert.Equal(codes.Length, said.Distinct().Count());
        Assert.DoesNotContain(FlowTexts.Problem("otro"), said);
    }
}

/// <summary>The geometry of the canvas (NodeCanvasTests of the Mac), and what is under the pointer.</summary>
public class NodeCanvasTests
{
    static readonly NodeSize Node = new(100, 50), Gap = new(20, 10);
    static Dictionary<string, NodePoint> Diamond => NodeLayout.Columns([["a"], ["b", "c"], ["d"]], Node, Gap);

    [Fact]
    public void ColumnsFollowTheConnections()
    {
        NodeLink[] links = [new("a", "b"), new("a", "c"), new("c", "d"), new("b", "e"), new("d", "e")];
        Assert.Equal(["a", "b,c", "d", "e"], NodeLayout.Stages(["a", "b", "e", "c", "d"], links).Select(c => string.Join(",", c)));
        // What goes around ends together, and never hangs.
        Assert.Equal(["a,b"], NodeLayout.Stages(["a", "b"], [new("a", "b"), new("b", "a")]).Select(c => string.Join(",", c)));
    }

    [Fact]
    public void ANewNodeCoversNothing()
    {
        var places = new Dictionary<string, NodePoint> { ["a"] = NodePoint.Zero, ["b"] = new(120, 0), ["c"] = new(240, 0) };
        Assert.True(FlowSamples.Same(NodeLayout.Inserting("n", new(120, 0), places, Node, Gap),
            ("n", new(120, 0)), ("a", NodePoint.Zero), ("b", new(240, 0)), ("c", new(360, 0))));
        // In an empty place nothing moves.
        Assert.True(FlowSamples.Same(NodeLayout.Inserting("n", new(60, 200), places, Node, Gap),
            ("n", new(60, 200)), ("a", NodePoint.Zero), ("b", new(120, 0)), ("c", new(240, 0))));
    }

    [Fact]
    public void AClickNearALineFindsIt()
    {
        var curve = new NodeCurve(NodePoint.Zero, new(100, 60));
        Assert.Equal((NodePoint.Zero, new NodePoint(100, 60), new NodePoint(50, 30)), (curve.Point(0), curve.Point(1), curve.Point(0.5)));
        Assert.True(curve.Distance(new(50, 33)) < 4);
        Assert.True(curve.Distance(new(50, 80)) > 20);
    }

    [Fact]
    public void ZoomKeepsThePointUnderTheFingers()
    {
        var view = new NodeViewport(1, new(30, 10));
        var anchor = new NodePoint(200, 100);
        var closer = view.Zoomed(1.6, anchor);
        Assert.Equal(1.6, closer.Scale);
        Assert.Equal(view.InCanvas(anchor).X, closer.InCanvas(anchor).X, 3);
        Assert.Equal(view.InCanvas(anchor).Y, closer.InCanvas(anchor).Y, 3);
        Assert.Equal((2.0, 0.35), (view.Zoomed(9, anchor).Scale, view.Zoomed(0, anchor).Scale));
        Assert.Equal(new NodePoint(7, 9), view.InCanvas(view.InView(new(7, 9))));
    }

    [Fact]
    public void EverythingFitsAndNeverGrows()
    {
        var places = Diamond;
        Assert.Equal((NodePoint.Zero, new NodePoint(120, -30), new NodePoint(120, 30)), (places["a"], places["b"], places["c"]));
        var box = NodeLayout.Bounds(places.Values, Node);
        Assert.Equal(new NodeRect(-50, -55, 340, 110), box);
        var small = NodeViewport.Fitting(box, new(218, 400));
        Assert.Equal(0.5, small.Scale);
        Assert.Equal(new NodePoint(109, 200), small.InView(new(box.MidX, box.MidY)));
        Assert.Equal(1.0, NodeViewport.Fitting(box, new(2000, 2000)).Scale);
        Assert.Equal(NodeViewport.Actual, NodeViewport.Fitting(NodeRect.Empty, new(0, 0)));
        Assert.True(NodeLayout.Bounds([], Node).IsEmpty);
    }

    [Fact]
    public void AMovedNodeSticksToTheLineOfAnother()
    {
        var (point, guides) = NodeLayout.Snapped(new(103, 40), [new(100, 0), new(300, 90)], 5);
        Assert.Equal(new NodePoint(100, 40), point);
        Assert.Equal([new NodeGuide(true, 100)], guides);
        Assert.Empty(NodeLayout.Snapped(new(50, 50), [], 5).Guides);
    }

    [Fact]
    public void ArrowsGoToTheNearestNodeThatWay()
    {
        var places = Diamond;
        Assert.Equal("b", NodeLayout.Neighbor("a", NodeDirection.Right, places));
        Assert.Equal("c", NodeLayout.Neighbor("b", NodeDirection.Down, places));
        Assert.Equal("b", NodeLayout.Neighbor("d", NodeDirection.Left, places));
        Assert.Null(NodeLayout.Neighbor("a", NodeDirection.Left, places));
    }

    [Fact]
    public void ThePointerFindsTheNodeOnTopItsPortAndTheNearestLine()
    {
        var places = Diamond;
        string[] order = ["a", "b", "c", "d"];
        Assert.Equal("b", NodeLayout.NodeAt(new(130, -40), order, places, Node));
        Assert.Null(NodeLayout.NodeAt(new(60, 0), order, places, Node));
        // Two nodes in the same place: the last drawn is the one on top.
        Assert.Equal("d", NodeLayout.NodeAt(NodePoint.Zero, order, new Dictionary<string, NodePoint> { ["a"] = NodePoint.Zero, ["d"] = NodePoint.Zero }, Node));

        // The port is where it is seen: at half the size, moved.
        var view = new NodeViewport(0.5, new(10, 20));
        Assert.Equal("a", NodeLayout.PortAt(new(37, 22), order, places, Node, view, 8));
        Assert.Null(NodeLayout.PortAt(new(60, 80), order, places, Node, view, 8));

        NodeLink[] links = [new("a", "b"), new("a", "c"), new("b", "gone")];
        var middle = NodeLayout.Curve(links[1], places, Node, view)!.Value.Point(0.5);
        Assert.Equal(links[1], NodeLayout.LinkAt(middle, links, places, Node, view, 6));
        Assert.Null(NodeLayout.LinkAt(new(300, 300), links, places, Node, view, 6));
        Assert.Null(NodeLayout.Curve(links[2], places, Node, view));
    }

    [Fact]
    public void ANodeReachedWithTheKeyboardComesIntoView()
    {
        var size = new NodeSize(300, 200);
        // Already in view: nothing moves.
        Assert.Equal(NodeViewport.Actual, NodeViewport.Actual.Revealing(new(20, 20, 100, 50), size));
        var right = NodeViewport.Actual.Revealing(new(400, 20, 100, 50), size);
        Assert.Equal(new NodePoint(-212, 0), right.Offset);
        Assert.Equal(new NodePoint(52, 0), NodeViewport.Actual.Revealing(new(-40, 20, 100, 50), size).Offset);
    }
}

/// <summary>The flow one source goes through in Ingreso, and what it leaves when the person changes it.</summary>
public class IngestFlowTests
{
    static readonly IngestDisks Usual = new("ARCH", "WORK");
    static string? Disk(string id, VolumeRole role) => (id, role) switch { ("a-id", VolumeRole.Archive) => "BODAS", ("w-id", VolumeRole.Work) => "RAPIDO", _ => null };

    static IngestDraft Draft(params IngestUnit[] units)
    {
        var draft = new IngestDraft { Source = @"E:\", Profile = "canal", Country = "es", Units = [.. units] };
        draft.LoadedKey = draft.SourceKey("ARCH");
        return draft;
    }

    static IngestUnit Unit(string id, string path, string category = "video", string family = "") =>
        new() { Id = id, Paths = [path], Category = category, DetectedFamily = family };

    [Fact]
    public void PhotosAndDroneOnlyWhenEverythingIsThat()
    {
        Assert.Equal("photos", IngestFlow.Preset(Draft(Unit("1", "a.jpg", "image"), Unit("2", "b.cr3", "raw_image"), Unit("3", "c.xml", "support")), "canon"));
        Assert.Equal("camera", IngestFlow.Preset(Draft(Unit("1", "a.jpg", "image"), Unit("2", "b.mp4")), "canon"));
        Assert.Equal("camera", IngestFlow.Preset(Draft(), ""));
        var drone = Unit("1", "a.mp4");
        drone.Camera = "dji-drone";
        Assert.Equal("drone", IngestFlow.Preset(Draft(drone), "dji"));
    }

    [Fact]
    public void TheFlowInUseIsTheVariantUntilThePersonChoosesAnother()
    {
        var variant = FlowSamples.Variant();
        JsonNode?[] flows = [FlowSamples.Camera, variant, FlowSamples.Json("""{"id": "music", "plannable": false, "stages": [[{"id": "card"}]]}""")];
        var choices = IngestFlow.Choices(flows, "card");
        Assert.Equal(["camera", "v-1"], choices.Select(c => c.Id));
        Assert.Empty(IngestFlow.Choices(flows, "stalker"));
        var flow = new IngestFlow();
        Assert.Equal("camera", flow.Rules(flows, choices, "camera")!.Id);
        flow.Chosen = "v-1";
        Assert.Equal("v-1", flow.Rules(flows, choices, "camera")!.Id);
        // One that no longer exists goes back to the one in use.
        flow.Chosen = "v-gone";
        Assert.Equal("camera", flow.Rules(flows, choices, "camera")!.Id);
        Assert.Null(new IngestFlow().Rules([], [], "camera"));
    }

    [Fact]
    public void AVariantPreparesOnceAndThePresetPutsEverythingBack()
    {
        var draft = Draft(Unit("1", "a.mp4"));
        var variant = new FlowRules(FlowSamples.Variant());
        var disks = Usual;
        Assert.True(draft.Flow.Prepare(draft, variant, ref disks, false, Disk));
        Assert.Equal(new IngestDisks("BODAS", "RAPIDO"), disks);
        Assert.Equal(("boda", "canal", "mx", "some", false), (draft.Project, draft.Profile, draft.Country, draft.CopyChoice, draft.Cleanup));
        // What it uses is not what is remembered for the next time.
        Assert.Equal(Usual, draft.Flow.Usual(disks));

        // The person changes something: preparing again writes over nothing.
        draft.Project = "boda en la playa";
        Assert.False(draft.Flow.Prepare(draft, variant, ref disks, false, Disk));
        Assert.Equal("boda en la playa", draft.Project);

        Assert.True(draft.Flow.Prepare(draft, new FlowRules(FlowSamples.Camera), ref disks, false, Disk));
        Assert.Equal(Usual, disks);
        Assert.Equal(("boda en la playa", "es", "all", true), (draft.Project, draft.Country, draft.CopyChoice, draft.Cleanup));
    }

    [Fact]
    public void AFlowNeverTurnsTheCleanupOn()
    {
        var draft = Draft(Unit("1", "a.mp4"));
        draft.Cleanup = false;
        var disks = Usual;
        draft.Flow.Prepare(draft, new FlowRules(FlowSamples.Variant(clean: true)), ref disks, false, Disk);
        Assert.False(draft.Cleanup);
        // Unchecked by hand under a variant that left it alone: the preset does not check it again.
        draft.Cleanup = true;
        draft.Flow.Prepare(draft, new FlowRules(FlowSamples.Variant("v-2", clean: true)), ref disks, false, Disk);
        draft.Cleanup = false;
        draft.Flow.Prepare(draft, new FlowRules(FlowSamples.Camera), ref disks, false, Disk);
        Assert.False(draft.Cleanup);
    }

    [Fact]
    public void ADiskThisPcDoesNotKnowAndAFolderOnTheWorkDiskKeepTheirOwnWay()
    {
        var draft = Draft(Unit("1", "a.mp4"));
        draft.SetCopyChoice("none");
        var disks = Usual;
        draft.Flow.Prepare(draft, new FlowRules(FlowSamples.Variant()), ref disks, true, (_, _) => null);
        Assert.Equal(Usual, disks);
        Assert.Equal("none", draft.CopyChoice);
    }

    [Fact]
    public void TheNextSourceTakesNothingOfTheVariantAndTheOneSetAsideKeepsIt()
    {
        var draft = Draft(Unit("1", "a.mp4"));
        var variant = new FlowRules(FlowSamples.Variant());
        var disks = Usual;
        draft.Flow.Prepare(draft, variant, ref disks, false, Disk);
        disks = draft.Flow.Leave(disks);
        Assert.Equal(Usual, disks);
        var next = draft.Next(@"F:\", "card");
        Assert.Equal((@"F:\", "", "canal", "es"), (next.Source, next.Project, next.Profile, next.Country));
        Assert.Null(next.Flow.Chosen);

        // Back to the first one, with another usual disk by now.
        disks = draft.Flow.Resume(draft, variant, new("OTRO", "WORK"));
        Assert.Equal(new IngestDisks("BODAS", "RAPIDO"), disks);
        Assert.Equal(("boda", "mx", "some"), (draft.Project, draft.Country, draft.CopyChoice));
        Assert.False(draft.Flow.Prepare(draft, variant, ref disks, false, Disk));
        Assert.Equal(new IngestDisks("OTRO", "WORK"), draft.Flow.Leave(disks));
    }

    [Fact]
    public void TheFlowSaysWhyItDoesNotStart()
    {
        var draft = Draft(Unit("1", "a.mp4"), Unit("2", "b.mp4"));
        var waits = new FlowRules(FlowSamples.Variant(absent: "wait", start: "all"));
        var offline = new Volume("RAPIDO", VolumeRole.Work, false, null, null, "");
        Assert.Contains("RAPIDO", IngestFlow.Blocker(waits, draft, null, true, offline));
        Assert.Null(IngestFlow.Blocker(waits, draft, null, true, offline with { Online = true }));
        draft.SetCopyChoice("none");
        Assert.NotNull(IngestFlow.Blocker(waits, draft, null, true, offline with { Online = true }));
        Assert.Null(IngestFlow.Blocker(new FlowRules(FlowSamples.Camera), draft, null, true, null));
        Assert.Null(IngestFlow.Blocker(null, draft, null, true, null));
    }

    [Fact]
    public void AFilterCountsWhatPassesAndAMarkByHandWins()
    {
        var draft = Draft(Unit("1", "a.mp4"), Unit("2", "b.jpg", "image"), Unit("3", "c.xml", "support"));
        var photos = new FlowRules(FlowSamples.Variant(start: "all", type: """{"video": false, "photo": true, "audio": false, "photos": "both"}"""));
        var filter = IngestFlow.Filter(photos, draft, false);
        Assert.NotNull(filter);
        Assert.Equal((1, 2), IngestFlow.Passing(filter, draft));
        Assert.Null(IngestFlow.Blocker(photos, draft, filter, true, null));
        draft.Units.RemoveAt(1);
        Assert.NotNull(IngestFlow.Blocker(photos, draft, filter, true, null));
        Assert.Null(IngestFlow.Filter(photos, draft, true));
        draft.SetCopyChoice("some");
        Assert.Null(IngestFlow.Filter(photos, draft, false));
    }

    [Fact]
    public void AnInsta360ClipTheFilterLeavesOutIsNotMarkedForEditing()
    {
        var draft = Draft(Unit("1", "a.insv", family: "insta360"), Unit("2", "b.insp", "image", "insta360"));
        draft.SetCopyChoice("all");
        Assert.True(J.B(draft.Assignments(), "a.insv", "work"));
        var said = draft.Assignments(new FlowFilter(["photo"], "both"));
        Assert.False(said.ContainsKey("a.insv"));
        Assert.True(J.B(said, "b.insp", "work"));
    }
}

/// <summary>The editor's calls through the real Rust engine, in temporary folders only.</summary>
public class RustEngineFlowTests
{
    sealed class Home : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "nuun-flows-" + Guid.NewGuid().ToString("N")[..8]);
        public string State => Path.Combine(Root, "state");
        public string Folder(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;
        public Task<JsonNode?> CallAsync(string method, JsonObject? parameters = null) =>
            EngineWrites.CallOnceAsync(RustEngineFactAttribute.Binary!, State, method, parameters ?? new JsonObject());

        public async Task<JsonNode?> FlowAsync(string id) =>
            J.Arr(await CallAsync("recipe"), "flows").FirstOrDefault(flow => J.S(flow, "id") == id);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [RustEngineFact]
    public async Task AVariantIsConnectedSavedUsedAndDeleted()
    {
        using var home = new Home();
        home.Folder("state");
        var camera = await home.FlowAsync("camera");
        Assert.NotNull(camera);
        var preset = FlowGraph.Of(camera);
        var edit = new FlowEditing(FlowDraft.Of(camera, "Sólo video"), new Dictionary<string, NodePoint>());

        // The canvas only applies the graphs the engine answers.
        var check = new FlowCheck(await home.CallAsync("flow_check", edit.Draft.Request()), preset);
        Assert.Empty(check.Problems);
        var addition = Assert.Single(check.Additions, a => a is { Node: "type", From: null, To: null });
        edit.Connect(addition.Graph, preset, edit.Places);
        var type = J.Arr(camera, "library").FirstOrDefault(block => J.S(block, "id") == "type");
        Assert.NotNull(type);
        edit.Set("photo", false, type);
        edit.Set("audio", false, type);
        Assert.Empty(new FlowCheck(await home.CallAsync("flow_check", edit.Draft.Request()), edit.Draft.Graph!).Problems);

        // Nothing passes: the engine says where, and does not save it.
        edit.Set("video", false, type);
        var wrong = new FlowCheck(await home.CallAsync("flow_check", edit.Draft.Request()), edit.Draft.Graph!);
        Assert.Contains(wrong.Problems, problem => problem is { Block: "type", Code: "passes_nothing" });
        Assert.Equal("invalid_flow", (await Assert.ThrowsAsync<EngineFailure>(() => home.CallAsync("flow_save", edit.Draft.Request()))).Code);
        edit.Undo();

        var id = J.S(await home.CallAsync("flow_save", edit.Draft.Request()), "id");
        Assert.NotEqual("", id);
        await home.CallAsync("flow_layout", new JsonObject { ["id"] = id, ["layout"] = new JsonObject { ["card"] = new JsonArray(12.5, -40) } });
        await home.CallAsync("flow_activate", new JsonObject { ["id"] = id });
        var saved = await home.FlowAsync(id);
        var rules = new FlowRules(saved);
        Assert.Equal(("camera", "Sólo video", 1), (rules.Base, rules.Title, rules.Revision));
        Assert.Equal("video", Assert.Single(rules.Filter!.Kinds));
        Assert.True(J.B(saved, "active"));
        Assert.Equal(12.5, J.D(J.Arr(saved, "layout", "card")[0]));
        // Read again, the draft is the one that was saved.
        var opened = FlowDraft.Of(saved, "");
        Assert.Equal(edit.Draft.Graph, opened.Graph);

        // Another window saved in between: the change is refused, not written over.
        await home.CallAsync("flow_save", (opened with { Title = "Video" }).Request());
        var stale = await Assert.ThrowsAsync<EngineFailure>(() => home.CallAsync("flow_save", (opened with { Title = "Otro" }).Request()));
        Assert.Equal("flow_changed", stale.Code);
        await home.CallAsync("flow_restore", new JsonObject { ["id"] = id, ["revision"] = 1 });
        Assert.Equal(("Sólo video", 3), (J.S(await home.FlowAsync(id), "title"), J.I(await home.FlowAsync(id), "revision")));

        await home.CallAsync("flow_delete", new JsonObject { ["id"] = id });
        Assert.Null(await home.FlowAsync(id));
        Assert.True(J.B(await home.FlowAsync("camera"), "active"));
    }

    [RustEngineFact]
    public async Task IngresoPlansThroughTheFlowItChose()
    {
        using var home = new Home();
        var source = home.Folder("src");
        var archive = home.Folder("arch");
        Directory.CreateDirectory(Path.Combine(source, "DCIM"));
        await File.WriteAllBytesAsync(Path.Combine(source, "DCIM", "C0001.MP4"), RandomNumberGenerator.GetBytes(4096));
        await EngineWrites.RegisterVolumeAsync(RustEngineFactAttribute.Binary!, home.State, "ARCH", "archive", archive, null, allowLocal: true);

        PlanRequest Request(string flow, bool confirm) => new(SourceCard.FromFolder(source), "prueba", "ARCH", null, confirm, null, false)
        {
            Profile = "canal", Country = "mx", City = "oaxaca", Flow = FlowRules.Request(flow, confirm, true, true, null, false),
        };
        async Task<PlanPreview> PlanAsync(string flow)
        {
            var document = await home.CallAsync("plan_document", Request(flow, true).Parameters());
            return PlanPreview.FromDocument(document!.GetValue<string>(), "ARCH", null);
        }

        var preset = await PlanAsync("camera");
        Assert.Equal(("prueba", 1), (preset.Project, preset.Files));
        Assert.False(preset.ReleasesSource);

        var draft = FlowDraft.Of(await home.FlowAsync("camera"), "Bodas") with { Defaults = new Dictionary<string, string> { ["project"] = "boda" } };
        var id = J.S(await home.CallAsync("flow_save", draft.Request()), "id");
        // What Ingreso says wins over what the variant would fill in.
        Assert.Equal("prueba", (await PlanAsync(id)).Project);

        // Archive only is still confirmed for each operation, also through a flow.
        var refused = await Assert.ThrowsAsync<EngineFailure>(() => home.CallAsync("plan_document", Request(id, false).Parameters()));
        Assert.Equal("confirmation_required", refused.Code);

        // A flow that waits for its editing disk does not start without it.
        var work = FlowRules.Blocks(await home.FlowAsync("camera")).First(b => J.S(b, "kind") == "copy" && J.S(b, "disk") != "archive");
        var edit = new FlowEditing(draft, new Dictionary<string, NodePoint>());
        edit.Set("absent", "wait", work);
        var waiting = J.S(await home.CallAsync("flow_save", edit.Draft.Request()), "id");
        Assert.Equal("work_required", (await Assert.ThrowsAsync<EngineFailure>(() => PlanAsync(waiting))).Code);
    }
}
