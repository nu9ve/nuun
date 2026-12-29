using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using Nu9ve.Engine;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

/// <summary>A light an app asks for (nu9ve-surface-v1 §3).</summary>
/// <param name="Color">One of the nine of nu9ve-controller-map-v1 §2.</param>
/// <param name="Motion">`solid`, `flash` or `pulse`.</param>
/// <param name="Rgb">The exact colour, `#rrggbb`; <paramref name="Color"/> stays the closest of the nine.</param>
public sealed record SurfaceLight(string Color, bool Dim = false, string Motion = "solid", string? Rgb = null);

/// <param name="State">`off`, `available`, `active` or `warning`.</param>
public sealed record SurfaceState(string Action, string State, SurfaceLight? Light = null)
{
    public static SurfaceState Off(string action) => new(action, "off");

    internal JsonObject ToJson()
    {
        var json = new JsonObject { ["action"] = Action, ["state"] = State };
        if (Light is not { } light) return json;
        var asked = new JsonObject { ["color"] = light.Color, ["dim"] = light.Dim, ["motion"] = light.Motion };
        if (light.Rgb is not null) asked["rgb"] = light.Rgb;
        json["light"] = asked;
        return json;
    }
}

/// <summary>An action of the app's catalog.</summary>
public sealed record SurfaceItem(string Id, string Title, string Group, string? Color = null)
{
    internal JsonObject ToJson()
    {
        var json = new JsonObject { ["id"] = Id, ["title"] = Title, ["group"] = Group, ["kind"] = "trigger" };
        if (Color is not null) json["color"] = Color;
        return json;
    }
}

/// <summary>An effect the agent draws (§4.1): the app declares it once and changes it only when its meaning changes.</summary>
/// <param name="Region">`quadrant`, `ring` or `all`.</param>
/// <param name="Once">Drawn for one cycle; the agent then says it ended.</param>
public sealed record SurfaceEffect(string Id, string Kind, string Anchor, string Region, string Color, string? Rgb = null,
    double? Energy = null, double? Level = null, bool Once = false)
{
    internal JsonObject ToJson()
    {
        var json = new JsonObject { ["type"] = "effect", ["id"] = Id, ["kind"] = Kind, ["anchor"] = Anchor, ["region"] = Region, ["color"] = Color };
        if (Rgb is not null) json["rgb"] = Rgb;
        if (Energy is { } energy) json["energy"] = Math.Clamp(energy, 0, 1);
        if (Level is { } level) json["level"] = Math.Clamp(level, 0, 1);
        if (Once) json["once"] = true;
        return json;
    }
}

/// <param name="ModeOk">False while the agent knows the device left the mode its profile assumes.</param>
public sealed record SurfaceDevice(string Device, string? Profile, string Port, bool ModeOk);

/// <summary>
/// nüün's side of nu9ve-surface-v1: it talks to the agent, the only owner of the controllers, over the named pipe that
/// `runtime\surface` names (§2.1), in frames of 4 bytes big-endian and JSON. On Windows nüün never opens a controller
/// itself: without an agent the buttons stay dark, and the client waits, by events of that folder, for one to come.
/// Its members and events run on the thread <c>post</c> brings them to; the pipe has its own.
/// </summary>
public sealed class SurfaceClient
{
    public const string Contract = "nu9ve-surface/1";
    public const int MaxFrame = 64 * 1024;
    const string PipePrefix = "nu9ve-surface-";
    /// <summary>§7: the quick looks after losing the agent, before waiting for its folder to change.</summary>
    const int QuickLooks = 10;
    static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(200);
    static readonly TimeSpan ConnectTime = TimeSpan.FromSeconds(2);

    readonly string app, runtime;
    readonly Action<Action> post;
    readonly Func<CancellationToken, Task<Stream?>> connect;
    readonly SemaphoreSlim wake = new(0);
    readonly CancellationTokenSource stopping = new();
    readonly Dictionary<string, SurfaceState> states = [];
    readonly List<SurfaceEffect> effects = [];
    IReadOnlyList<SurfaceItem> catalog;
    HashSet<string> effectKinds = [];
    ChannelWriter<JsonObject>? outgoing;
    FolderWatch? watch;
    Task? running;
    volatile bool stopped;

    /// <param name="agentFolder">nu9ve-agent-v1 §1.</param>
    /// <param name="post">Runs something on the window's thread, in order.</param>
    /// <param name="connect">Opens the agent's pipe, or answers null; the real one unless a test gives its own.</param>
    public SurfaceClient(string app, IReadOnlyList<SurfaceItem> catalog, IEnumerable<SurfaceState> states, string agentFolder, Action<Action> post,
        Func<CancellationToken, Task<Stream?>>? connect = null)
    {
        this.app = app;
        this.catalog = catalog;
        this.post = post;
        runtime = Path.Combine(agentFolder, "runtime");
        this.connect = connect ?? ConnectAsync;
        foreach (var state in states) this.states[state.Action] = state;
    }

    public event Action? Changed;
    /// <summary>An action of the catalog, from a controller.</summary>
    public event Action<string>? Pressed;
    /// <summary>A `once` effect ended.</summary>
    public event Action<string>? EffectDone;

    public bool Connected { get; private set; }
    public IReadOnlyList<SurfaceDevice> Devices { get; private set; } = [];
    public bool Hidden { get; private set; }

    public void Start()
    {
        if (running is not null || stopped) return;
        watch = new FolderWatch(runtime, Wake);
        watch.Start();
        running = Task.Run(RunAsync);
    }

    void Wake()
    {
        if (wake.CurrentCount == 0) wake.Release();
    }

    // ---------- What the app says ----------

    /// <summary>The app's states now: only those that changed are sent.</summary>
    public void Update(IEnumerable<SurfaceState> next)
    {
        var changed = new JsonArray();
        foreach (var state in next)
        {
            if (states.TryGetValue(state.Action, out var known) && known == state) continue;
            states[state.Action] = state;
            changed.Add((JsonNode)state.ToJson());
        }
        if (changed.Count > 0) Send(new JsonObject { ["type"] = "states", ["states"] = changed });
    }

    public void SetCatalog(IReadOnlyList<SurfaceItem> items)
    {
        if (items.SequenceEqual(catalog)) return;
        catalog = items;
        Send(new JsonObject { ["type"] = "catalog", ["catalog"] = Catalog() });
    }

    /// <summary>The effects that last, now: the ones no longer there stop, the same ones stay as they are.</summary>
    public void SetEffects(IReadOnlyList<SurfaceEffect> wanted)
    {
        foreach (var gone in effects.Where(effect => !effect.Once && wanted.All(other => other.Id != effect.Id)).ToList())
        {
            effects.Remove(gone);
            if (effectKinds.Contains(gone.Kind)) Send(new JsonObject { ["type"] = "effect_stop", ["id"] = gone.Id });
        }
        foreach (var effect in wanted) Play(effect);
    }

    /// <summary>Puts an effect on, or replaces the one with its id. Sent only to an agent that draws that kind.</summary>
    public void Play(SurfaceEffect effect)
    {
        var index = effects.FindIndex(other => other.Id == effect.Id);
        if (index >= 0 && effects[index] == effect) return;
        if (index >= 0) effects[index] = effect;
        else effects.Add(effect);
        if (effectKinds.Contains(effect.Kind)) Send(effect.ToJson());
    }

    /// <summary>§5: nüün came to the front, so the page follows it. It also ends <see cref="Hidden"/>.</summary>
    public void Focus()
    {
        Hidden = false;
        Send(new JsonObject { ["type"] = "focus", ["active"] = true });
    }

    /// <summary>§7.1: nüün has no window open and stays in the notification area, or opened one.</summary>
    public void SetHidden(bool hidden)
    {
        if (hidden == Hidden) return;
        Hidden = hidden;
        Send(new JsonObject { ["type"] = "hidden", ["hidden"] = hidden });
    }

    /// <summary>
    /// The app leaves: everything off and no effects, a moment for the agent to draw that, then `bye`. The task ends
    /// when the pipe closed; it does not need the window's thread.
    /// </summary>
    public Task LeaveAsync(TimeSpan moment)
    {
        if (stopped) return Task.CompletedTask;
        Update(states.Values.Select(state => SurfaceState.Off(state.Action)).ToList());
        SetEffects([]);
        stopped = true;
        watch?.Dispose();
        var (writer, task) = (outgoing, running);
        outgoing = null;
        return Task.Run(async () =>
        {
            if (writer is not null)
            {
                await Task.Delay(moment).ConfigureAwait(false);
                writer.TryWrite(new JsonObject { ["type"] = "bye" });
                writer.TryComplete();
            }
            else stopping.Cancel();
            Wake();
            if (task is not null) await task.ConfigureAwait(false);
        });
    }

    void Send(JsonObject message) => outgoing?.TryWrite(message);

    JsonArray Catalog()
    {
        var items = new JsonArray();
        foreach (var item in catalog) items.Add((JsonNode)item.ToJson());
        return items;
    }

    // ---------- What the agent says ----------

    void Opened(ChannelWriter<JsonObject> writer)
    {
        if (stopped) { writer.TryComplete(); return; }
        outgoing = writer;
        Connected = true;
        var all = new JsonArray();
        foreach (var state in states.Values.OrderBy(state => state.Action, StringComparer.Ordinal)) all.Add((JsonNode)state.ToJson());
        var hello = new JsonObject
        {
            ["type"] = "hello", ["contract"] = Contract, ["app"] = app, ["pid"] = Environment.ProcessId, ["process_start_us"] = OwnStart(),
            ["profile_id"] = null, ["catalog"] = Catalog(), ["states"] = all,
        };
        if (Hidden) hello["hidden"] = true;
        Send(hello);
        Changed?.Invoke();
    }

    void Lost(ChannelWriter<JsonObject> writer)
    {
        if (outgoing is not null && outgoing != writer) return;
        outgoing = null;
        Connected = false;
        Devices = [];
        effectKinds = [];
        // A moment that did not end with this connection is not played again on the next one.
        effects.RemoveAll(effect => effect.Once);
        Changed?.Invoke();
    }

    void Received(JsonNode message)
    {
        switch (J.S(message, "type"))
        {
            case "welcome":
                effectKinds = [.. J.Strings(message, "effects")];
                foreach (var effect in effects.Where(effect => effectKinds.Contains(effect.Kind))) Send(effect.ToJson());
                ReadDevices(message);
                break;
            case "devices":
                ReadDevices(message);
                break;
            case "action" when J.S(message, "action") is { Length: > 0 } action:
                Pressed?.Invoke(action);
                break;
            case "effect_done":
                var id = J.S(message, "id");
                effects.RemoveAll(effect => effect.Once && effect.Id == id);
                EffectDone?.Invoke(id);
                break;
            // §4: the types it does not know are ignored; after `released` the agent closes.
        }
    }

    void ReadDevices(JsonNode message)
    {
        Devices = J.Arr(message, "devices").Where(device => J.S(device, "device").Length > 0)
            .Select(device => new SurfaceDevice(J.S(device, "device"), J.S(device, "profile") is { Length: > 0 } profile ? profile : null,
                J.S(device, "port"), J.OptionalBool(device, "mode_ok") ?? true)).ToList();
        Changed?.Invoke();
    }

    static ulong OwnStart()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return EngineRegistryRecord.FileTimeToUnixMicroseconds(process.StartTime.ToFileTimeUtc());
    }

    // ---------- The pipe ----------

    async Task RunAsync()
    {
        var looks = 1;
        while (!stopped)
        {
            try
            {
                if (looks == 0) { await wake.WaitAsync(stopping.Token).ConfigureAwait(false); looks = QuickLooks; }
                if (await connect(stopping.Token).ConfigureAwait(false) is { } stream)
                {
                    await ServeAsync(stream).ConfigureAwait(false);
                    looks = QuickLooks;
                }
                else looks--;
                if (!stopped && looks > 0) await Task.Delay(BetweenLooks, stopping.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    async Task ServeAsync(Stream stream)
    {
        var messages = Channel.CreateUnbounded<JsonObject>(new UnboundedChannelOptions { SingleReader = true });
        post(() => Opened(messages.Writer));
        using var over = new CancellationTokenSource();
        await using (stream.ConfigureAwait(false))
        {
            var reading = ReadAsync(stream, over.Token);
            var writing = WriteAsync(stream, messages.Reader, over.Token);
            // Either end closes it: the agent went away, or `bye` was the last thing to write.
            await Task.WhenAny(reading, writing).ConfigureAwait(false);
            over.Cancel();
            await Task.WhenAll(reading, writing).ConfigureAwait(false);
        }
        messages.Writer.TryComplete();
        post(() => Lost(messages.Writer));
    }

    async Task ReadAsync(Stream stream, CancellationToken cancel)
    {
        var head = new byte[4];
        try
        {
            while (true)
            {
                await stream.ReadExactlyAsync(head, cancel).ConfigureAwait(false);
                var size = BinaryPrimitives.ReadUInt32BigEndian(head);
                if (size is 0 or > MaxFrame) return;
                var payload = new byte[size];
                await stream.ReadExactlyAsync(payload, cancel).ConfigureAwait(false);
                JsonNode? message;
                try { message = JsonNode.Parse(payload); }
                catch (JsonException) { continue; }
                if (message is JsonObject known) post(() => Received(known));
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    static async Task WriteAsync(Stream stream, ChannelReader<JsonObject> messages, CancellationToken cancel)
    {
        try
        {
            await foreach (var message in messages.ReadAllAsync(cancel).ConfigureAwait(false))
            {
                var payload = Encoding.UTF8.GetBytes(message.ToJsonString());
                if (payload.Length > MaxFrame) continue;
                var frame = new byte[payload.Length + 4];
                BinaryPrimitives.WriteUInt32BigEndian(frame, (uint)payload.Length);
                payload.CopyTo(frame, 4);
                await stream.WriteAsync(frame, cancel).ConfigureAwait(false);
                await stream.FlushAsync(cancel).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    /// <summary>
    /// The agent's pipe, or null: only the one its file names, of a process of this user that is still the one that wrote
    /// it, and only if that process is who serves it (§2.1).
    /// </summary>
    async Task<Stream?> ConnectAsync(CancellationToken cancel)
    {
        var file = Path.Combine(runtime, "surface");
        if (EnginePipeEndpoint.ReadEndpointFile(file, PipePrefix) is not { ProcessStartUs: { } start } endpoint
            || !NamesContract(file) || !RecordingSignal.IsAlive((int)endpoint.Pid, start)) return null;
        var pipe = new NamedPipeClientStream(".", endpoint.Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(ConnectTime, cancel).ConfigureAwait(false);
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var server) && server == endpoint.Pid) return pipe;
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException) { }
        catch (OperationCanceledException)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        await pipe.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    static bool NamesContract(string file)
    {
        try { return J.S(JsonNode.Parse(File.ReadAllText(file)), "contract") == Contract; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
}
