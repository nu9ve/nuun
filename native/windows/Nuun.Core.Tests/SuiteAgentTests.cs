using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Nu9ve.Agent;
using Nu9ve.Engine;
using Nuun.Core.Library;
using Nuun.Core.Suite;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>An agent in memory: it answers what it is told to and remembers what it was asked.</summary>
sealed class FakeAgent : IAgentLink
{
    public bool Running { get; set; } = true;
    public Dictionary<string, Func<JsonObject, JsonNode?>> Answers { get; } = [];
    public List<(string Method, JsonObject Parameters)> Calls { get; } = [];

    public bool Serves(string capability) => Running && capability == LightsClient.Capability;

    public Task<JsonNode?> CallAsync(string method, JsonObject parameters, string capability, TimeSpan timeout, CancellationToken cancel = default)
    {
        if (!Serves(capability)) return Task.FromException<JsonNode?>(EngineException.FromClient("engine_unavailable", ""));
        Calls.Add((method, parameters));
        try { return Task.FromResult(Answers.TryGetValue(method, out var answer) ? answer(parameters) : new JsonObject()); }
        catch (EngineException error) { return Task.FromException<JsonNode?>(error); }
    }

    public JsonObject Asked(string method) => Calls.Last(call => call.Method == method).Parameters;
    public bool WasAsked(string method) => Calls.Exists(call => call.Method == method);
}

/// <summary>The lights of the suite as nüün shows and edits them, against an agent in memory.</summary>
public class SuiteLightsTests
{
    const string InventoryJson = """
        {"revision": 7,
         "bridges": [{"id": "hue:a", "brand": "hue", "state": "needs_pairing", "name": "Bridge"}],
         "fixtures": [
           {"id": "l1", "brand": "hue", "name": "Desk", "capabilities": ["on", "brightness", "color", "temperature"], "reachable": true,
            "state": {"on": true, "brightness": 40, "mirek": 300}, "preview": "#ffcc88"},
           {"id": "l2", "brand": "hue", "name": "Ceiling", "capabilities": ["on", "brightness"], "reachable": true, "state": {"on": true, "brightness": 60}},
           {"id": "l3", "brand": "kasa", "name": "Plug", "capabilities": ["on"], "reachable": false, "state": {"on": false}},
           {"id": "l4", "brand": "kasa", "name": "Old", "capabilities": ["on"], "reachable": true, "writable": false, "state": {"on": true}, "read_only": {"message": "why"}}],
         "groups": [{"id": "g1", "name": "Studio", "members": ["l1", "l2", "gone"]}],
         "scenes": [{"id": "s1", "name": "Night", "group": "g1", "active": true}, {"id": "s2", "name": "Day", "group": "g1", "active": false}]}
        """;

    const string LooksJson = """
        {"favorites": ["calm"], "own": ["scene-night"], "chosen": [], "suite": ["work"],
         "looks": [{"id": "calm", "title": "Calm", "layer": "suite", "color": "#112233", "states": [{"target": "l1", "state": {"on": true}}]},
                   {"id": "work", "title": "Work", "layer": "suite", "states": []},
                   {"id": "scene-night", "title": "Night", "layer": "app", "scene": "s1"}],
         "transitions": [{"id": "soft", "title": "Soft", "ms": 800}]}
        """;

    const string SuiteJson = """
        {"contract": "nu9ve-lights/1", "layer": "suite", "later": 5, "recording": {"look": "rec"},
         "looks": [{"id": "calm", "title": "Calm", "later": 1, "states": [{"target": "suite:group:desk", "state": {"on": true}}]},
                   {"id": "rec", "title": "Recording", "states": []}],
         "groups": [{"id": "suite:group:desk", "title": "Desk", "members": ["l1"]}, {"id": "suite:group:all", "title": "All", "members": ["l1", "l2"]}]}
        """;

    static LightsInventory Inventory => LightsInventory.Read(JsonNode.Parse(InventoryJson));

    /// <summary>An agent with these lights that keeps what is written to it.</summary>
    static (FakeAgent Agent, Dictionary<string, JsonNode?> Files) Agent()
    {
        var agent = new FakeAgent();
        var files = new Dictionary<string, JsonNode?> { ["suite"] = JsonNode.Parse(SuiteJson), ["app"] = null };
        agent.Answers["lights"] = _ => JsonNode.Parse(InventoryJson);
        agent.Answers["lights_looks"] = _ => JsonNode.Parse(LooksJson);
        agent.Answers["lights_library"] = parameters => new JsonObject { ["document"] = files[J.S(parameters, "layer")]?.DeepClone() };
        agent.Answers["lights_library_write"] = parameters =>
        {
            files[J.S(parameters, "layer")] = J.At(parameters, "document")?.DeepClone();
            return new JsonObject();
        };
        return (agent, files);
    }

    [Fact]
    public void ACardSumsUpItsLights()
    {
        var cards = HomeLights.Cards(Inventory);
        Assert.Equal(["g1", "l3", "l4"], cards.Select(card => card.Id));
        Assert.Equal(["l1", "l2"], cards[0].Members);
        Assert.Equal((true, 50.0, "#ffcc88"), (cards[0].On, cards[0].Brightness!.Value, cards[0].Preview!));
        Assert.True(cards[0] is { Dimmable: true, Writable: true, ReadOnly: false });
        Assert.True(cards[1] is { On: false, Reachable: false, Writable: false, ReadOnly: false });
        Assert.True(cards[2] is { On: true, Writable: false, ReadOnly: true });
    }

    [Fact]
    public void ThePresetsAreTheLooksAndThenTheScenes()
    {
        var presets = HomeLights.Presets(Inventory, LightsView.Read(JsonNode.Parse(LooksJson)));
        Assert.Equal(["look:calm", "look:scene-night", "look:work", "s2", "s1"], presets.Select(preset => preset.Id));
        Assert.True(presets[0].Editable);
        Assert.False(presets[1].Editable);
        // A look that recalls a scene is on while its scene is.
        Assert.True(presets[1].Active);
        Assert.Equal("Studio", presets[1].Detail);
        Assert.True(HomeLights.Presets(Inventory, null, "s2")[0].Active);
    }

    [Fact]
    public void WhatWasSentIsShownUntilTheLightAnswers()
    {
        static LightsEvent Event(string json) => LightsEvent.Read(JsonNode.Parse(json));
        var sent = HomeLights.Apply([Event("""{"seq": 8, "type": "state", "fixture": "l1", "expected": true, "state": {"brightness": 90}}""")], Inventory);
        Assert.Equal(8UL, sent.Revision);
        Assert.Equal(90.0, sent.Fixture("l1")!.Shown.Brightness);
        Assert.Equal(40.0, sent.Fixture("l1")!.State.Brightness);

        var failed = HomeLights.Apply([Event("""{"seq": 9, "type": "failed", "target": "g1", "code": "rejected"}""")], sent);
        Assert.Equal(40.0, failed.Fixture("l1")!.Shown.Brightness);

        var off = HomeLights.Apply([Event("""{"seq": 9, "type": "state", "fixture": "l1", "state": {"on": false}, "preview": null}""")], sent);
        Assert.False(off.Fixture("l1")!.Shown.On);
        Assert.Null(off.Fixture("l1")!.ShownPreview);

        var scenes = HomeLights.Apply([Event("""{"seq": 9, "type": "look", "scene": "s2"}"""), Event("""{"seq": 10, "type": "bridge", "bridge": "hue:a", "bridge_state": "paired"}""")], Inventory);
        Assert.Equal("s2", Assert.Single(scenes.Scenes, scene => scene.Active).Id);
        Assert.Equal("paired", Assert.Single(scenes.Bridges).State);
    }

    [Fact]
    public void ALookTakesOnlyWhatEachLightCanDo()
    {
        var states = HomeLights.Capture(Inventory, ["l1", "l2", "l3", "l4"]);
        Assert.Equal(["l1", "l2", "l3"], states.Select(state => J.S(state, "target")));
        Assert.Equal(300, J.I(states[0], "state", "mirek"));
        Assert.Equal(60, J.I(states[1], "state", "brightness"));
        // One that is off is only off.
        Assert.Equal("""{"on":false}""", states[2]!["state"]!.ToJsonString());
    }

    [Theory]
    [InlineData("  Día de Grabación ", "dia-de-grabacion")]
    [InlineData("¡!", "look")]
    [InlineData("Calm", "calm-2")]
    public void AnIdComesFromTheTitle(string title, string id) => Assert.Equal(id, HomeLights.LookId(title, ["calm"]));

    [Fact]
    public void AColourGoesToTheLightAndBack()
    {
        Assert.Null(LightColor.Parse("112233"));
        Assert.Equal("#ff0000", LightColor.Hex(LightColor.Parse("#ff0000")!.Value));
        var (x, y) = LightColor.ToXy(1, 0, 0);
        var back = LightColor.FromXy(x, y);
        Assert.True(back.R > 0.95 && back.R > back.G && back.R > back.B);
    }

    // ---------- The store of Inicio ----------

    [Fact]
    public async Task WithoutAnAgentThereAreNoLights()
    {
        var store = new HomeLightsStore(new LightsClient(new FakeAgent { Running = false }));
        await store.ReloadAsync();
        Assert.False(store.HasLights);
        Assert.Empty(store.Cards);
        Assert.Equal("engine_unavailable", store.Error!.Code);
        await new HomeLightsStore(null).ReloadAsync();
    }

    [Fact]
    public async Task AFavouriteSceneBecomesALookOfNuun()
    {
        var (agent, files) = Agent();
        var store = new HomeLightsStore(new LightsClient(agent));
        await store.ReloadAsync();
        Assert.Equal(3, store.Lit);
        Assert.Equal("look:calm", Assert.Single(store.FavoritePresets).Id);
        // The look of nüün that only recalls a scene is not said twice.
        Assert.DoesNotContain(store.Catalog, preset => preset.Id == "look:scene-night");

        await store.ToggleFavoriteAsync(store.Presets.First(preset => preset.Id == "s2"));
        Assert.Null(store.Error);
        var id = Assert.Single(J.Strings(files["app"], "selection", "favorites"));
        Assert.Equal("s2", J.S(HomeLights.FindLook(files["app"] as JsonObject, id), "scene"));
        Assert.Equal("nuun", J.S(agent.Asked("lights_library_write"), "app"));
    }

    [Fact]
    public async Task ASceneIsRecalledAndALookIsSet()
    {
        var (agent, _) = Agent();
        var store = new HomeLightsStore(new LightsClient(agent));
        await store.ReloadAsync();
        await store.ApplyAsync(store.Presets.First(preset => preset.Id == "s2"));
        Assert.Equal("s2", J.S(agent.Asked("lights_look_set"), "scene"));
        Assert.Equal("s2", store.Applied);

        agent.Answers["lights_look_set"] = _ => JsonNode.Parse("""{"skipped": [{"target": "l3", "reason": "not_found"}]}""");
        await store.ApplyAsync(store.Presets.First(preset => preset.Id == "look:calm"));
        Assert.Equal("calm", J.S(agent.Asked("lights_look_set"), "look"));
        // Not everything changed: the look is not said to be on.
        Assert.Equal("s2", store.Applied);
        Assert.Equal("l3", Assert.Single(store.Skipped).Target);
    }

    [Fact]
    public async Task ABrokenLibraryIsNotWrittenOver()
    {
        var (agent, _) = Agent();
        agent.Answers["lights_library"] = _ => new JsonObject { ["document"] = null, ["problem"] = "broken" };
        var store = new HomeLightsStore(new LightsClient(agent));
        await store.ReloadAsync();
        Assert.False(await store.SaveAsync(new PresetDraft(null, "New", null, null, ["l1"], true)));
        Assert.Equal("invalid_library", store.Error!.Code);
        Assert.False(agent.WasAsked("lights_library_write"));
    }

    [Fact]
    public async Task APresetIsSavedAmongTheSuites()
    {
        var (agent, files) = Agent();
        var store = new HomeLightsStore(new LightsClient(agent));
        await store.ReloadAsync();
        Assert.False(await store.SaveAsync(new PresetDraft(null, "Empty", null, null, [], true)));
        Assert.Equal("empty_state", store.Error!.Code);
        Assert.True(await store.SaveAsync(new PresetDraft(null, " Calm ", "#445566", "soft", ["l1"], true)));
        var look = HomeLights.FindLook(files["suite"] as JsonObject, "calm-2");
        Assert.Equal("Calm", J.S(look, "title"));
        Assert.Equal("l1", J.S(Assert.Single(J.Arr(look, "states")), "target"));
        Assert.Equal(5, J.I(files["suite"], "later"));
        Assert.True(await store.DeleteAsync("calm-2"));
        Assert.Null(HomeLights.FindLook(files["suite"] as JsonObject, "calm-2"));
    }

    [Fact]
    public async Task PairingWaitsForTheButton()
    {
        var (agent, _) = Agent();
        var asked = 0;
        agent.Answers["lights_pair"] = _ => ++asked < 3 ? throw EngineException.FromClient("link_button", "") : new JsonObject();
        var store = new HomeLightsStore(new LightsClient(agent));
        await store.PairAsync("hue:a", every: TimeSpan.Zero);
        Assert.Equal(3, asked);
        Assert.Null(store.Error);
        Assert.Null(store.Pairing);

        asked = -10;
        await store.PairAsync("hue:a", attempts: 2, every: TimeSpan.Zero);
        Assert.Equal("link_button", store.Error!.Code);
    }

    // ---------- «Luces de la suite» ----------

    static SuiteLightsLibrary Library => SuiteLightsLibrary.Read(JsonNode.Parse(SuiteJson) as JsonObject, null);

    [Fact]
    public void AGroupInUseAndTheRecordingLookStay()
    {
        var library = Library;
        Assert.False(library.CanDeleteLook("rec"));
        Assert.Same(library, library.DeleteLook("rec"));
        Assert.Equal("calm", Assert.Single(library.LooksUsing("suite:group:desk")).Id);
        Assert.Same(library, library.DeleteGroup("suite:group:desk"));
        Assert.Null(library.DeleteLook("calm").DeleteGroup("suite:group:desk").Group("suite:group:desk"));
    }

    [Fact]
    public void ThePlanAsksOnlyForWhatChanged()
    {
        var library = Library;
        Assert.True(library.PlanTo(library).IsEmpty);
        Assert.Empty(library.ChangesTo(library));

        var moved = library.MoveGroup("suite:group:all", -1);
        var order = library.PlanTo(moved);
        Assert.Equal(["suite:group:all", "suite:group:desk"], order.OrderGroups!);
        Assert.False(order.WriteLooks);
        Assert.Single(library.ChangesTo(moved));

        var draft = library.EditLook("calm", look => look with { Title = "Calmer" }).SetFavorite("calm", true)
            .AddGroup("Desk", ["l2"], out var added).DeleteGroup("suite:group:all");
        Assert.Equal("suite:group:desk-2", added);
        var plan = library.PlanTo(draft);
        Assert.True(plan is { WriteLooks: true, WriteSelection: true, OrderGroups: null });
        Assert.Equal(added, Assert.Single(plan.SetGroups).Id);
        Assert.Equal("suite:group:all", Assert.Single(plan.DeleteGroups));
        Assert.Equal(4, library.ChangesTo(draft).Count);
        Assert.Null(draft.Problem);
        Assert.NotNull(draft.EditGroup(added, group => group with { Members = [] }).Problem);
    }

    [Fact]
    public async Task TheDraftIsWrittenByTheAgentAndTheRestOfTheFileStays()
    {
        var (agent, files) = Agent();
        var editor = new SuiteLightsEditor(new LightsClient(agent));
        await editor.LoadAsync();
        Assert.Equal("soft", Assert.Single(editor.Transitions).Id);
        editor.Edit(editor.Draft.EditLook("calm", look => look with { Color = "#010203" }).SetShown("calm", true));
        Assert.True(await editor.SaveAsync());
        Assert.Equal(2, editor.Saved);
        Assert.Empty(editor.Changes);
        var look = HomeLights.FindLook(files["suite"] as JsonObject, "calm");
        Assert.Equal("#010203", J.S(look, "color"));
        Assert.Equal(1, J.I(look, "later"));
        Assert.Equal(5, J.I(files["suite"], "later"));
        Assert.Equal(["calm"], J.Strings(files["app"], "selection", "show"));
    }

    [Fact]
    public async Task WhatAnotherAppChangedMeanwhileIsNotWrittenOver()
    {
        var (agent, files) = Agent();
        var editor = new SuiteLightsEditor(new LightsClient(agent));
        await editor.LoadAsync();
        editor.Edit(editor.Draft.EditLook("calm", look => look with { Title = "Mine" }));
        J.Arr(files["suite"], "looks")[0]!["title"] = "Theirs";
        Assert.False(await editor.SaveAsync());
        Assert.Equal("changed_elsewhere", editor.Error!.Code);
        Assert.False(agent.WasAsked("lights_library_write"));
        Assert.Equal("Theirs", editor.Draft.Look("calm")!.Title);
    }
}

/// <summary>nüün's side of nu9ve-surface-v1, against an agent at the other end of a pipe of this test.</summary>
public sealed class SurfaceClientTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "nuun-surface-" + Guid.NewGuid().ToString("N")[..8]);
    readonly object window = new();

    public SurfaceClientTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, recursive: true);

    static async Task<JsonNode> ReadAsync(Stream stream, CancellationToken cancel)
    {
        var head = new byte[4];
        await stream.ReadExactlyAsync(head, cancel);
        var payload = new byte[BinaryPrimitives.ReadUInt32BigEndian(head)];
        await stream.ReadExactlyAsync(payload, cancel);
        return JsonNode.Parse(payload)!;
    }

    static async Task SayAsync(Stream stream, string json, CancellationToken cancel)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        var head = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(head, (uint)payload.Length);
        await stream.WriteAsync(head, cancel);
        await stream.WriteAsync(payload, cancel);
        await stream.FlushAsync(cancel);
    }

    /// <summary>The next message of that type; the ones before it are left behind.</summary>
    static async Task<JsonNode> NextAsync(Stream stream, string type, CancellationToken cancel)
    {
        while (true)
        {
            var message = await ReadAsync(stream, cancel);
            if (J.S(message, "type") == type) return message;
        }
    }

    [Fact]
    public async Task ItPresentsItselfFollowsTheAgentAndSaysGoodbye()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var name = "nuun-surface-test-" + Guid.NewGuid().ToString("N");
        await using var agent = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var once = 0;
        async Task<Stream?> Connect(CancellationToken cancel)
        {
            if (Interlocked.Increment(ref once) > 1) return null;
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(cancel);
            return pipe;
        }
        var home = new CatchUpCycle { Screen = SurfaceScreen.Home, Count = 1 };
        // The window's thread is a lock here: one thing at a time, in order.
        var client = new SurfaceClient("nuun", CatchUpCycle.Catalog("yellow"), home.States, root, action => { lock (window) action(); }, Connect);
        var pressed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Pressed += action => pressed.TrySetResult(action);
        client.Changed += () => { if (client.Devices.Count > 0) seen.TrySetResult(); };
        lock (window) { client.SetEffects(home.Effects); client.Start(); }

        await agent.WaitForConnectionAsync(limit.Token);
        var hello = await ReadAsync(agent, limit.Token);
        Assert.Equal("hello", J.S(hello, "type"));
        Assert.Equal(SurfaceClient.Contract, J.S(hello, "contract"));
        Assert.Equal("nuun", J.S(hello, "app"));
        Assert.Equal(Environment.ProcessId, J.I(hello, "pid"));
        Assert.Equal(home.States.Count, J.Arr(hello, "states").Count);

        // An effect is sent only to an agent that says it draws that kind.
        await SayAsync(agent, """{"type": "welcome", "effects": ["particles"], "devices": [{"device": "d1", "port": "Launchpad Pro", "profile": "novation-launchpad-pro"}]}""", limit.Token);
        Assert.Equal("catchup", J.S(await NextAsync(agent, "effect", limit.Token), "id"));
        await seen.Task.WaitAsync(limit.Token);
        Assert.Equal("Launchpad Pro", Assert.Single(client.Devices).Port);

        await SayAsync(agent, """{"type": "something later"}""", limit.Token);
        await SayAsync(agent, """{"type": "action", "action": "catchup.start"}""", limit.Token);
        Assert.Equal(CatchUpCycle.Start, await pressed.Task.WaitAsync(limit.Token));

        // Only what changed is sent.
        lock (window) client.Update((home with { Busy = true, Count = 0 }).States);
        var changed = J.Arr(await NextAsync(agent, "states", limit.Token), "states");
        Assert.Equal([CatchUpCycle.Start, CatchUpCycle.Cancel, CatchUpCycle.Resize], changed.Select(state => J.S(state, "action")).Order(StringComparer.Ordinal));

        Task leaving;
        lock (window) leaving = client.LeaveAsync(TimeSpan.FromMilliseconds(10));
        Assert.Equal("bye", J.S(await NextAsync(agent, "bye", limit.Token), "type"));
        await leaving.WaitAsync(limit.Token);
    }

    [Fact]
    public async Task WithoutAnAgentItLeavesAtOnce()
    {
        var client = new SurfaceClient("nuun", [], [], root, action => { lock (window) action(); });
        client.Start();
        await client.LeaveAsync(TimeSpan.Zero).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(client.Connected);
    }
}
