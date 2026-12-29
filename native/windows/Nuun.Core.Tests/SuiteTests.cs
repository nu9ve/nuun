using System.Text.Json.Nodes;
using Nuun.Core.CatchUp;
using Nuun.Core.Engine;
using Nuun.Core.Library;
using Nuun.Core.Suite;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>Where nüün looks for the suite: a QA run never reaches the person's folders.</summary>
public class SuiteFoldersTests
{
    static readonly string Local = Path.Combine(Path.GetTempPath(), "nuun-local");
    static readonly string Qa = Path.Combine(Path.GetTempPath(), "nuun-qa");

    static SuiteFolders From(string? qa, params (string Name, string Value)[] set) =>
        SuiteFolders.From(name => name == "LOCALAPPDATA" ? Local : set.Where(pair => pair.Name == name).Select(pair => pair.Value).FirstOrDefault(), qa);

    [Fact]
    public void OutsideQaTheyAreTheSuites()
    {
        var folders = From(null);
        var suite = Path.Combine(Local, "nu9ve");
        Assert.Equal(new SuiteFolders(Path.Combine(suite, "engines"), null, Path.Combine(suite, "controllers"), Path.Combine(suite, "recording"),
            Path.Combine(suite, "installed")) { AgentHome = Path.Combine(suite, "agent") }, folders);
    }

    [Fact]
    public void AQaRunHasItsOwnFoldersAndNoAgent()
    {
        var folders = From(Qa);
        Assert.Equal(new SuiteFolders(null, null, Path.Combine(Qa, "controllers"), Path.Combine(Qa, "recording"), Path.Combine(Qa, "installed")), folders);
        Assert.Null(folders.AgentHome);
    }

    [Fact]
    public void ATestAgentBringsItsMapsAndNothingOfThePersons()
    {
        var agent = Path.Combine(Qa, "suite", "agent");
        var folders = From(Qa, ("NU9VE_AGENT_DIR", agent), ("NU9VE_ENGINES_DIR", Path.Combine(Qa, "engines")));
        Assert.Equal(agent, folders.Agent);
        Assert.Equal(agent, folders.AgentHome);
        Assert.Equal(Path.Combine(Qa, "engines"), folders.Engines);
        Assert.Equal(Path.Combine(Qa, "suite", "controllers"), folders.Controllers);
        Assert.Equal(Path.Combine(Qa, "suite", "recording"), folders.Recording);
        Assert.Null(folders.Installed);
        // Without its registry, a test agent never falls back to the person's.
        Assert.Null(From(null, ("NU9VE_AGENT_DIR", agent)).Engines);
    }

    [Fact]
    public void ARelativeVariableTurnsItsFolderOff()
    {
        var folders = From(null, ("NU9VE_CONTROLLERS_DIR", "controllers"), ("NU9VE_AGENT_DIR", "agent"));
        Assert.Null(folders.Controllers);
        Assert.Null(folders.Agent);
        Assert.Null(folders.AgentHome);
        Assert.Null(folders.Recording);
    }

    [Theory]
    [InlineData("stalker", true)]
    [InlineData("sound-shop2", true)]
    [InlineData("Stalker", false)]
    [InlineData("..", false)]
    [InlineData("", false)]
    public void ANameOfTheSuiteIsPlain(string name, bool valid) => Assert.Equal(valid, SuiteFolders.IsName(name));
}

/// <summary>The apps' maps and what clashes between them, always in a temporary folder.</summary>
public sealed class ControllerTests : IDisposable
{
    const string Launchpad = "novation-launchpad-pro";
    readonly string root = Path.Combine(Path.GetTempPath(), "nuun-controllers-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    void Map(string profile, string app, string json)
    {
        Directory.CreateDirectory(Path.Combine(root, profile));
        File.WriteAllText(Path.Combine(root, profile, app + ".json"), json);
    }

    static string Launchpads(string mappings, string zones = "", bool enabled = true) => $$"""
        {"schemaVersion": 1, "enabled": {{(enabled ? "true" : "false")}}, "devices": [{"match": "Launchpad Pro", "profile": "{{Launchpad}}",
         "mappings": [{{mappings}}], "zones": [{"when": "always", "controls": [{{zones}}]}]}]}
        """;

    [Fact]
    public void TheCoresModelsComeWithTheApp()
    {
        Assert.Equal(5, MidiProfile.Bundled.Count);
        var launchpad = MidiProfile.Find(MidiProfile.Bundled, Launchpad);
        Assert.NotNull(launchpad);
        Assert.NotNull(launchpad.Layout);
        Assert.NotNull(launchpad.PageControl);
        var pad = launchpad.Control("pad-1-8");
        Assert.NotNull(pad);
        Assert.Equal(new MidiAddress("note", 1, 0x58), pad.Address);
        Assert.Equal(pad, launchpad.Control(pad.Address));
    }

    [Fact]
    public void WithoutMapsThereIsNothingToShow()
    {
        var overview = ControllerOverview.Build(ControllerMaps.Read(root), MidiProfile.Bundled, []);
        Assert.Equal(0, overview.MapCount);
        Assert.Empty(overview.People);
        Assert.Empty(overview.Conflicts);
    }

    [Fact]
    public void EachClashSaysWhoWins()
    {
        var page = MidiProfile.Find(MidiProfile.Bundled, Launchpad)!.PageControl!;
        Map("_", "stalker", Launchpads($$"""{"control": "{{page}}", "action": "notes.capture"}, {"control": "pad-2-1", "action": "a"}, {"control": "pad-2-1", "action": "b"}""", "\"pad-1-1\""));
        Map("_", "soundbender", Launchpads("", "\"pad-1-1\""));
        Map("_", "roto", "{ broken");
        var maps = ControllerMaps.Read(root);
        var overview = ControllerOverview.Build(maps, MidiProfile.Bundled, []);

        Assert.Equal(3, overview.MapCount);
        var device = Assert.Single(overview.Devices);
        Assert.True(device.HasFace);
        Assert.Equal("Launchpad Pro", device.Title);
        Assert.Equal(["soundbender", "stalker"], device.Control("pad-1-1")!.LiveApps);
        Assert.True(device.Control(page)!.IsPage);
        // A free control is on the face too.
        Assert.Empty(device.Control("pad-8-8")!.Uses);

        ConflictWinner Winner(ControllerConflictKind kind) => Assert.Single(overview.Conflicts, conflict => conflict.Kind == kind).Winner;
        Assert.Equal(ConflictWinner.FirstConnected, Winner(ControllerConflictKind.Zone));
        Assert.Equal(ConflictWinner.PageChange, Winner(ControllerConflictKind.Reserved));
        Assert.Equal(ConflictWinner.FirstInMap, Winner(ControllerConflictKind.Repeated));
        Assert.Equal(ConflictWinner.Skipped, Winner(ControllerConflictKind.Unreadable));

        var recording = ControllerOverview.Build(maps, MidiProfile.Bundled, ["stalker"]);
        var zone = Assert.Single(recording.Conflicts, conflict => conflict.Kind == ControllerConflictKind.Zone);
        Assert.Equal(ConflictWinner.RecordingApp, zone.Winner);
        Assert.Equal("stalker", zone.WinnerApp);
    }

    [Fact]
    public void MapsOfTwoPeopleNeverClashAndOneThatIsOffClaimsNothing()
    {
        Map("_", "stalker", Launchpads("", "\"pad-1-1\""));
        Map("ana", "soundbender", Launchpads("""{"control": "pad-3-3", "action": "x"}""", "\"pad-1-1\"", enabled: false));
        var overview = ControllerOverview.Build(ControllerMaps.Read(root), MidiProfile.Bundled, []);
        Assert.Empty(overview.Conflicts);
        Assert.Equal(["_", "ana"], overview.People.Select(person => person.Id));
        Assert.True(Assert.Single(overview.People[1].Devices[0].Control("pad-3-3")!.Uses).Disabled);
    }

    [Theory]
    [InlineData("""{"schemaVersion": 2, "enabled": true}""")]
    [InlineData("""{"schemaVersion": 1}""")]
    [InlineData("""{"schemaVersion": 1, "enabled": true, "devices": [{"match": "x"}]}""")]
    [InlineData("""{"schemaVersion": 1, "enabled": true, "devices": [{"match": "x", "mappings": [{"action": "a", "color": "teal"}]}]}""")]
    [InlineData("[]")]
    public void AMapTheAgentWouldSkipIsSkipped(string json) => Assert.Throws<FormatException>(() => ControllerMapFile.Parse(json));

    [Fact]
    public void WhoRecordsIsWhoIsAlive()
    {
        Directory.CreateDirectory(root);
        void Signal(string app, string state, int pid) => File.WriteAllText(Path.Combine(root, app + ".json"),
            $$"""{"contract": "nu9ve-recording/1", "app": "{{app}}", "state": "{{state}}", "pid": {{pid}}, "process_start_us": 5}""");
        Signal("stalker", "recording", 10);
        Signal("clipper", "recording", 11);
        Signal("soundbender", "idle", 10);
        File.WriteAllText(Path.Combine(root, "roto.json"), "{");
        Assert.Equal(["stalker"], RecordingSignal.RecordingApps(root, (pid, start) => pid == 10 && start == 5));
        Assert.Empty(RecordingSignal.RecordingApps(null));
    }

    /// <summary>nu9ve-sound-v1: the sounds go quiet from the preparation of a capture, not only once it records.</summary>
    [Fact]
    public void SoundsAreQuietFromThePreparation()
    {
        Directory.CreateDirectory(root);
        void Signal(string state, int pid) => File.WriteAllText(Path.Combine(root, "stalker.json"),
            $$"""{"contract": "nu9ve-recording/1", "app": "stalker", "state": "{{state}}", "pid": {{pid}}, "process_start_us": 5}""");
        static bool Alive(int pid, ulong start) => pid == 10 && start == 5;
        Assert.False(RecordingSignal.Quiet(root, Alive));
        foreach (var (state, pid, quiet) in new[] { ("preparing", 10, true), ("recording", 10, true), ("idle", 10, false), ("recording", 11, false) })
        {
            Signal(state, pid);
            Assert.Equal(quiet, RecordingSignal.Quiet(root, Alive));
        }
        Assert.False(RecordingSignal.Quiet(null));
    }
}

/// <summary>`suitePage` in `controllers\suite.json`, the one file of that folder nüün writes for everybody.</summary>
public sealed class SuitePageTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "nuun-suite-page-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    void Write(string json)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(SuitePage.FileIn(root), json);
    }

    [Fact]
    public void TheDefaultIsWrittenOnlyOnce()
    {
        Assert.Null(SuitePage.Read(root));
        Assert.True(SuitePage.WriteDefault(root));
        Assert.True(SuitePage.Same(SuitePage.Proposal, SuitePage.Read(root)));
        SuitePage.Write(SuitePage.Empty, root);
        Assert.False(SuitePage.WriteDefault(root));
        Assert.Empty(SuitePage.Read(root)!.Mappings);
        // Nothing half written stays beside it.
        Assert.Equal(SuitePage.FileIn(root), Assert.Single(Directory.GetFiles(root)));
    }

    [Fact]
    public void ThePageFollowsTheNewNameOfDevyat()
    {
        Write("""
            {"schemaVersion": 1, "later": 5, "suitePage": {"devices": [{"match": "Launchpad Pro",
              "mappings": [{"control": "left-8", "action": "suite.app.open", "argument": {"app": "stalker", "url": "stalker://controls"}}],
              "fill": [{"with": "looks", "from": ["nuun", "stalker"], "controls": ["pad-8-1"]}]}]}}
            """);
        Assert.False(SuitePage.RenameStalker(root, ["nuun", "stalker"]));
        Assert.True(SuitePage.RenameStalker(root, ["devyat", "nuun"]));
        var page = SuitePage.Read(root)!;
        Assert.Equal("devyat", page.Mapping("left-8")!.App);
        Assert.Equal("devyat://controls", page.Mapping("left-8")!.Url);
        Assert.Equal(["nuun", "devyat"], page.Fills[0].From);
        Assert.Equal(5, J.I(JsonNode.Parse(File.ReadAllText(SuitePage.FileIn(root))), "later"));
        Assert.False(SuitePage.RenameStalker(root, ["devyat"]));
        Assert.True(Nuun.Core.Library.CaptureNames.IsBundle("C:\\x\\a.devyat") && Nuun.Core.Library.CaptureNames.IsBundle("a.STALKER"));
    }

    [Fact]
    public void WhatItDoesNotKnowStays()
    {
        Write("""
            {"schemaVersion": 1, "devices": [{"match": "nano", "pageControl": null}], "later": 5,
             "suitePage": {"enabled": false, "devices": [
               {"match": "Launchpad Pro", "mappings": [{"control": "pad-1-1", "action": "suite.app.open", "argument": {"app": "kyu", "keys": "cmd+k", "later": [1]}}]},
               {"match": "Other", "mappings": []}]}}
            """);
        var page = SuitePage.Read(root)!;
        Assert.False(page.Enabled);
        Assert.Equal("cmd+k", page.Mapping("pad-1-1")!.Keys);
        SuitePage.Write(page.With("pad-1-2", new SuiteMapping("", SuiteAction.Look, "nuun", Look: "calma")), root);

        var written = JsonNode.Parse(File.ReadAllText(SuitePage.FileIn(root)));
        Assert.Equal(5, J.I(written, "later"));
        Assert.Equal("nano", J.S(J.Arr(written, "devices")[0], "match"));
        var devices = J.Arr(written, "suitePage", "devices");
        Assert.Equal("Other", J.S(devices[1], "match"));
        var mappings = J.Arr(devices[0], "mappings");
        Assert.Equal(1, J.I(J.Arr(mappings[0], "argument", "later")[0]));
        Assert.Equal("pad-1-2", J.S(mappings[1], "control"));

        SuitePage.Write(null, root);
        Assert.Null(SuitePage.Read(root));
        Assert.Equal(5, J.I(JsonNode.Parse(File.ReadAllText(SuitePage.FileIn(root))), "later"));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("[]")]
    public void ABrokenFileIsNeverWrittenOver(string text)
    {
        Write(text);
        Assert.Throws<InvalidSuiteFileException>(() => SuitePage.Read(root));
        Assert.Throws<InvalidSuiteFileException>(() => SuitePage.Write(SuitePage.Proposal, root));
        Assert.Throws<InvalidSuiteFileException>(() => SuitePage.WriteDefault(root));
        Assert.Equal(text, File.ReadAllText(SuitePage.FileIn(root)));
    }

    [Fact]
    public void ThePreviewFillsWhatNobodyUses()
    {
        var cells = SuitePage.Proposal.Preview(new Dictionary<string, string> { ["devyat"] = "red", ["fractos"] = "", ["nuun"] = "yellow" });
        Assert.Equal(new SuiteCell(SuiteCellKind.Open, "devyat", "devyat://controls", "red"), cells["left-8"]);
        // In the suite's order, and devyat, which already has its button, is not said twice.
        Assert.Equal(new SuiteCell(SuiteCellKind.FillApp, "nuun", "", "yellow"), cells["left-1"]);
        Assert.Equal(new SuiteCell(SuiteCellKind.FillApp, "fractos", "", ""), cells["left-2"]);
        Assert.False(cells.ContainsKey("left-3"));
        Assert.Equal(SuiteCellKind.FillLook, cells["pad-8-1"].Kind);
    }

    [Fact]
    public void OnlyAnAppThatNamesItselfIsInstalled()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "nuun.json"), """{"app": "nuun", "color": "yellow"}""");
        File.WriteAllText(Path.Combine(root, "kyu.json"), """{"app": "kyu", "color": "teal"}""");
        File.WriteAllText(Path.Combine(root, "nove.json"), """{"app": "stalker"}""");
        File.WriteAllText(Path.Combine(root, "roto.json"), "{");
        var installed = SuitePage.InstalledApps(root);
        Assert.Equal(["kyu", "nuun"], installed.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("yellow", installed["nuun"]);
        Assert.Equal("", installed["kyu"]);
    }
}

/// <summary>«Poner al día» on the Launchpad: what each state lights, and nüün's own map.</summary>
public sealed class CatchUpSurfaceTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "nuun-launchpad-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    static SurfaceState State(CatchUpCycle cycle, string action) => Assert.Single(cycle.States, state => state.Action == action);

    static List<PendingPad> Pads(int count) => [.. Enumerable.Range(0, count).Select(i => new PendingPad($"p{i}", "yellow", i % 2 == 0, i == 1))];

    [Fact]
    public void EveryStateSaysEveryActionOfTheCatalog()
    {
        var catalog = CatchUpCycle.Catalog("yellow").Select(item => item.Id).Order(StringComparer.Ordinal).ToList();
        foreach (var screen in Enum.GetValues<SurfaceScreen>())
            foreach (var phase in Enum.GetValues<SurfacePhase>())
                Assert.Equal(catalog, new CatchUpCycle { Screen = screen, Phase = phase, Pads = Pads(3) }.States.Select(state => state.Action).Order(StringComparer.Ordinal));
        Assert.All(new CatchUpCycle().States, state => Assert.Equal("off", state.State));
    }

    [Fact]
    public void AtHomeOnlyThePadThatOpensItCalls()
    {
        var home = new CatchUpCycle { Screen = SurfaceScreen.Home, Count = 3, Pads = Pads(3) };
        Assert.Equal("pulse", State(home, CatchUpCycle.Start).Light!.Motion);
        Assert.Equal("off", State(home, CatchUpCycle.Confirm).State);
        Assert.Equal("active", State(home, CatchUpCycle.Pending(0)).State);
        Assert.Equal("red", State(home, CatchUpCycle.Pending(1)).Light!.Color);
        Assert.Equal("off", State(home, CatchUpCycle.Pending(3)).State);
        Assert.Equal("warning", State(home with { Warned = "p1" }, CatchUpCycle.Pending(1)).State);
        Assert.Equal(CatchUpCycle.StartPad, Assert.Single(home.Effects).Anchor);
        Assert.False((home with { Busy = true }).CanStart);
        Assert.Empty((home with { Count = 0 }).Effects);
    }

    [Fact]
    public void InARunGreenGoesOnAndRedStops()
    {
        var run = new CatchUpCycle { Screen = SurfaceScreen.Run, Advance = SurfaceAdvance.Ready };
        Assert.True(run.CanConfirm);
        Assert.False(State(run, CatchUpCycle.Confirm).Light!.Dim);
        Assert.True(State(run with { Advance = SurfaceAdvance.Blocked }, CatchUpCycle.Confirm).Light!.Dim);
        Assert.Equal(2, run.Effects.Count);

        var applying = run with { Phase = SurfacePhase.Running, Progress = CatchUpCycle.Step(0.51) };
        Assert.False(applying.CanConfirm);
        Assert.True(applying.CanCancel);
        Assert.Equal("pulse", State(applying, CatchUpCycle.Cancel).Light!.Motion);
        Assert.Equal(0.35, Assert.Single(applying.Effects).Level!.Value, 3);
        Assert.Equal("warning", State(run with { Phase = SurfacePhase.Failed }, CatchUpCycle.Confirm).State);
    }

    [Fact]
    public void ThePendingRowsHavePages()
    {
        var second = new CatchUpCycle { Screen = SurfaceScreen.Home, Pads = Pads(40), Page = 1 };
        Assert.Equal(2, second.Pages);
        Assert.Equal(8, second.Shown.Count);
        Assert.False(State(second, CatchUpCycle.Previous).Light!.Dim);
        Assert.True(State(second, CatchUpCycle.Next).Light!.Dim);
        Assert.Equal("off", State(second with { Pads = Pads(4), Page = 0 }, CatchUpCycle.Next).State);
        Assert.Equal("pad-3-1", CatchUpCycle.PendingControl(0));
        Assert.Equal("pad-6-8", CatchUpCycle.PendingControl(31));
    }

    [Theory]
    [InlineData(1, 0.8, 0, "yellow")]
    [InlineData(0.9, 0.9, 0.9, "white")]
    [InlineData(1, 0, 0.05, "red")]
    [InlineData(0.2, 0.4, 1, "blue")]
    public void AColourHasItsNearestOfTheNine(double red, double green, double blue, string name) => Assert.Equal(name, CatchUpCycle.Nearest(red, green, blue));

    [Fact]
    public void TheFactoryMapIsOneTheAgentReads()
    {
        var map = CatchUpMap.Open(root, out var problem);
        Assert.Null(problem);
        Assert.True(map!.Enabled);
        var device = Assert.Single(ControllerMapFile.Parse(File.ReadAllText(CatchUpMap.FileIn(root))).Devices);
        Assert.Equal(6 + CatchUpCycle.PageSize, device.Mappings.Count);
        Assert.Equal(device.Mappings.Count, device.Mappings.Select(mapping => mapping.Control).Distinct().Count());
        Assert.Empty(ControllerMaps.Read(root).Clashes(MidiProfile.Bundled));

        Assert.Null(map.SetEnabled(false));
        Assert.False(CatchUpMap.Open(root, out _)!.Enabled);
    }

    [Fact]
    public void WhatThePersonPlacedIsNeverMoved()
    {
        var path = CatchUpMap.FileIn(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // «Poner al día» where the 21st pending row would go.
        File.WriteAllText(path, """
            {"schemaVersion": 1, "enabled": true, "later": 5, "devices": [{"match": "Launchpad Pro", "profile": "novation-launchpad-pro",
             "mappings": [{"control": "pad-5-5", "action": "catchup.start"}]}]}
            """);
        Assert.NotNull(CatchUpMap.Open(root, out _));
        var text = File.ReadAllText(path);
        var mappings = Assert.Single(ControllerMapFile.Parse(text).Devices).Mappings;
        Assert.Equal("pad-5-5", Assert.Single(mappings, mapping => mapping.Action == CatchUpCycle.Start).Control);
        Assert.DoesNotContain(mappings, mapping => mapping.Action == CatchUpCycle.Pending(20));
        Assert.Equal(6 + CatchUpCycle.PageSize - 1, mappings.Count);
        Assert.Equal(5, J.I(JsonNode.Parse(text), "later"));
    }

    [Fact]
    public void ABrokenMapIsKept()
    {
        var path = CatchUpMap.FileIn(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ broken");
        Assert.Null(CatchUpMap.Open(root, out var problem));
        Assert.NotNull(problem);
        Assert.Equal("{ broken", File.ReadAllText(path));
    }
}

/// <summary>Luces among Inicio's panels, and what the window asks the engine in one shot.</summary>
public class SuiteInTheWindowTests
{
    [Fact]
    public void LucesIsAControlOfInicioThatCanBeHiddenAndFolded()
    {
        var layout = new HomeLayout();
        Assert.Equal([HomePanel.Lights, HomePanel.Links], layout.Columns().Controls);
        layout.SetHidden(HomePanel.Lights, true);
        layout.SetCollapsed(HomePanel.Lights, true);
        var again = HomeLayout.Parse(layout.Serialize());
        Assert.True(again.IsHidden(HomePanel.Lights));
        Assert.True(again.IsCollapsed(HomePanel.Lights));
        Assert.Equal([HomePanel.Links], again.Columns().Controls);
    }

    [Fact]
    public void WhoWorksOnAProjectIsReadInOneShot() => Assert.True(LiveEngineCalls.AnsweredOnce("suite_lease"));
}
