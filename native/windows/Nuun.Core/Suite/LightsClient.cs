using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Nu9ve.Agent;
using Nu9ve.Engine;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

/// <summary>A layer of the looks' library (nu9ve-lights-v1 §5).</summary>
public sealed record LightsLayer(string Name, string? App = null)
{
    public static readonly LightsLayer Suite = new("suite");
    public static LightsLayer Of(string app) => new("app", app);

    internal JsonObject ToJson()
    {
        var json = new JsonObject { ["layer"] = Name };
        if (App is not null) json["app"] = App;
        return json;
    }
}

/// <summary>What <see cref="LightsClient.WatchAsync"/> says: one of the three.</summary>
public sealed record LightsUpdate(LightsInventory? Inventory = null, IReadOnlyList<LightsEvent>? Events = null, EngineException? Unavailable = null);

/// <summary>
/// The suite's lights through the agent, its only owner (nu9ve-lights-v1 §8): nüün never talks to a bridge. Without an
/// agent that serves <see cref="Capability"/> nothing here works, and <see cref="IsAvailable"/> says so by reading a file.
/// </summary>
public sealed class LightsClient(IAgentLink link)
{
    public const string Capability = "lights_v1";
    /// <summary>The hold the agent takes while this machine records (§6.1): no app takes it nor lets it go.</summary>
    public const string RecordingHold = "suite:recording";

    static readonly TimeSpan CallTime = TimeSpan.FromSeconds(5);
    static readonly TimeSpan EventWait = TimeSpan.FromSeconds(15);

    public bool IsAvailable => link.Serves(Capability);

    public async Task<LightsInventory> InventoryAsync(CancellationToken cancel = default) =>
        LightsInventory.Read(await CallAsync("lights", new JsonObject(), cancel: cancel));

    public async Task<LightsView> LooksAsync(string app, CancellationToken cancel = default) =>
        LightsView.Read(await CallAsync("lights_looks", new JsonObject { ["app"] = app }, cancel: cancel));

    public async Task<LightsResult> SetLookAsync(string look, string app) =>
        LightsResult.Read(await CallAsync("lights_look_set", new JsonObject { ["app"] = app, ["look"] = look }));

    /// <summary>Recalls a scene of a bridge.</summary>
    public async Task<LightsResult> RecallAsync(string scene, string app) =>
        LightsResult.Read(await CallAsync("lights_look_set", new JsonObject { ["scene"] = scene, ["app"] = app }));

    /// <summary>One light, room, zone or group of the suite to one state.</summary>
    public async Task<LightsResult> SetAsync(string target, LightState state, string app) =>
        LightsResult.Read(await CallAsync("lights_set", new JsonObject { ["target"] = target, ["state"] = state.ToJson(), ["app"] = app }));

    /// <summary>Pairs a bridge after the person pressed its button; `link_button` means not yet.</summary>
    public Task PairAsync(string bridge) => CallAsync("lights_pair", new JsonObject { ["bridge"] = bridge });

    /// <summary>A layer's file as it is, or null when there is none; the problem when it is there and does not read.</summary>
    public async Task<(JsonObject? Document, string? Problem)> LibraryAsync(LightsLayer layer, CancellationToken cancel = default)
    {
        var answer = await CallAsync("lights_library", layer.ToJson(), cancel: cancel);
        return (J.Copy(J.At(answer, "document")) as JsonObject, Lights.Text(answer, "problem"));
    }

    /// <summary>Writes a layer's whole file through the agent, its only writer.</summary>
    public Task WriteLibraryAsync(LightsLayer layer, JsonObject document)
    {
        var parameters = layer.ToJson();
        parameters["document"] = document.DeepClone();
        return CallAsync("lights_library_write", parameters);
    }

    /// <summary>Creates a group of the suite, or replaces the one with that id where it is.</summary>
    public Task SetGroupAsync(string id, string title, IReadOnlyList<string> members) => CallAsync("lights_group_set",
        new JsonObject { ["group"] = new JsonObject { ["id"] = id, ["title"] = title, ["members"] = J.Array(members) } });

    /// <summary>`in_use` when a look names it.</summary>
    public Task DeleteGroupAsync(string id) => CallAsync("lights_group_delete", new JsonObject { ["group"] = id });

    /// <summary>Every group of the suite, once, in its new order.</summary>
    public Task OrderGroupsAsync(IReadOnlyList<string> ids) => CallAsync("lights_groups_order", new JsonObject { ["order"] = J.Array(ids) });

    public async Task<LightsEvents> EventsAsync(ulong after, TimeSpan wait, CancellationToken cancel = default) =>
        LightsEvents.Read(await CallAsync("lights_events", new JsonObject { ["after"] = after, ["wait_ms"] = (int)wait.TotalMilliseconds }, wait, cancel));

    /// <summary>
    /// Follows the lights: the inventory first, then each group of events; the inventory again when the agent says it or
    /// the library changed. The wait is the agent's, so nothing runs while nothing changes. Without the agent it says so
    /// and looks again every <paramref name="retry"/>, until <paramref name="cancel"/>.
    /// </summary>
    public async IAsyncEnumerable<LightsUpdate> WatchAsync(TimeSpan retry, [EnumeratorCancellation] CancellationToken cancel = default)
    {
        ulong? revision = null;
        while (!cancel.IsCancellationRequested)
        {
            LightsUpdate? update = null;
            try
            {
                if (revision is not { } after)
                {
                    var inventory = await InventoryAsync(cancel);
                    revision = inventory.Revision;
                    update = new LightsUpdate(Inventory: inventory);
                }
                else
                {
                    var batch = await EventsAsync(after, EventWait, cancel);
                    revision = batch.Reset || batch.Events.Any(item => item.Type is "inventory" or "library") ? null : batch.Revision;
                    if (!batch.Reset && batch.Events.Count > 0) update = new LightsUpdate(Events: batch.Events);
                }
            }
            catch (EngineException error)
            {
                revision = null;
                update = new LightsUpdate(Unavailable: error);
            }
            catch (OperationCanceledException) { yield break; }
            if (update is null) continue;
            yield return update;
            if (update.Unavailable is null) continue;
            try { await Task.Delay(retry, cancel); }
            catch (OperationCanceledException) { yield break; }
        }
    }

    Task<JsonNode?> CallAsync(string method, JsonObject parameters, TimeSpan extra = default, CancellationToken cancel = default) =>
        link.CallAsync(method, parameters, Capability, CallTime + extra, cancel);
}
