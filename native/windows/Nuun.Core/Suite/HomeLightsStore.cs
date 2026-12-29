using System.Text.Json.Nodes;
using Nu9ve.Engine;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

/// <summary>
/// What nüün shows of the lights and what it asks the agent for, for the panel in Inicio (`HomeLightsStore` on Mac).
/// It follows the agent only while the panel is on screen. Everything runs on the thread that calls it.
/// </summary>
/// <param name="client">Null when this run has no agent to ask.</param>
public sealed class HomeLightsStore(LightsClient? client)
{
    static readonly TimeSpan Retry = TimeSpan.FromSeconds(20);

    CancellationTokenSource? following;

    public event Action? Changed;

    public LightsInventory? Inventory { get; private set; }
    public LightsView? View { get; private set; }
    /// <summary>The id of the last preset nüün put.</summary>
    public string? Applied { get; private set; }
    public EngineException? Error { get; private set; }
    /// <summary>What the last command did not touch.</summary>
    public IReadOnlyList<LightsSkip> Skipped { get; private set; } = [];
    /// <summary>The bridge whose button nüün waits for.</summary>
    public string? Pairing { get; private set; }
    public bool Busy { get; private set; }

    public bool HasLights => Inventory is { Fixtures.Count: > 0 };
    public IReadOnlyList<LightCard> Cards => Inventory is null ? [] : HomeLights.Cards(Inventory);
    public IReadOnlyList<LightPreset> Presets => Inventory is null ? [] : HomeLights.Presets(Inventory, View, Applied);
    public IReadOnlyList<LightsTransition> Transitions => View?.Transitions ?? [];
    public int Lit => Inventory?.Fixtures.Count(fixture => fixture.Shown.On == true) ?? 0;

    public IReadOnlyList<LightPreset> FavoritePresets
    {
        get
        {
            var all = Presets;
            return (View?.Favorites ?? []).Select(id => all.FirstOrDefault(preset => preset.Look == id)).OfType<LightPreset>().ToList();
        }
    }

    /// <summary>Everything that can be put: a look of nüün that only recalls a scene is not said twice.</summary>
    public IReadOnlyList<LightPreset> Catalog
    {
        get
        {
            var all = Presets;
            return all.Where(preset => View?.Look(preset.Look) is not { Layer: "app", Scene: { } scene } || all.All(other => other.Id != scene)).ToList();
        }
    }

    public bool IsFavorite(LightPreset preset) => preset.Look is { } look
        ? View?.Favorites.Contains(look) == true
        : (View?.Favorites ?? []).Any(id => View?.Look(id)?.Scene == preset.Scene);

    // ---------- Following ----------

    /// <summary>Follows the lights until <see cref="Stop"/>. Asking twice is asking once.</summary>
    public async void Follow()
    {
        if (client is null || following is not null) return;
        var own = following = new CancellationTokenSource();
        try
        {
            await foreach (var update in client.WatchAsync(Retry, own.Token))
            {
                if (update.Unavailable is not null) { Inventory = null; View = null; }
                else if (update.Inventory is { } inventory)
                {
                    Inventory = inventory;
                    await LoadLooksAsync(own.Token);
                }
                else if (update.Events is { } events && Inventory is { } known)
                {
                    // What could not be sent is said; what was expected of it goes away with it.
                    if (events.LastOrDefault(item => item.Type == "failed") is { } failed)
                        Error = EngineException.FromClient(failed.Code ?? "failed", known.NameOf(failed.Target ?? failed.Fixture ?? ""));
                    Inventory = HomeLights.Apply(events, known);
                }
                if (own.IsCancellationRequested) break;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (following == own) following = null;
            own.Dispose();
        }
    }

    public void Stop()
    {
        var old = following;
        following = null;
        old?.Cancel();
    }

    /// <summary>«Actualizar»: reads the lights and the looks once.</summary>
    public async Task ReloadAsync()
    {
        if (client is null) return;
        try
        {
            Inventory = await client.InventoryAsync();
            await LoadLooksAsync(default);
            Error = null;
        }
        catch (EngineException error) { Inventory = null; View = null; Error = error; }
        Changed?.Invoke();
    }

    async Task LoadLooksAsync(CancellationToken cancel)
    {
        try { View = client is null ? null : await client.LooksAsync(HomeLights.App, cancel); }
        catch (EngineException) { View = null; }
    }

    // ---------- Acting ----------

    public void Dismiss() { Error = null; Changed?.Invoke(); }

    public async Task ApplyAsync(LightPreset preset)
    {
        var sent = await ActAsync(agent => preset.Look is { } look ? agent.SetLookAsync(look, HomeLights.App) : agent.RecallAsync(preset.Scene ?? preset.Id, HomeLights.App));
        if (!sent || Skipped.Count > 0) return;
        Applied = preset.Id;
        Changed?.Invoke();
    }

    /// <summary>Only on or off, so what it shows when it comes back is what it had.</summary>
    public Task ToggleAsync(string target, bool on) => SetAsync(target, new LightState(On: on));

    /// <summary>It also turns the light on, as one expects of a slider.</summary>
    public Task BrightnessAsync(string target, double value) =>
        SetAsync(target, new LightState(On: true, Brightness: Math.Round(Math.Clamp(value, 0, 100), 1)));

    public Task ColorAsync(string target, double red, double green, double blue) =>
        SetAsync(target, new LightState(Xy: LightColor.ToXy(red, green, blue)));

    public Task TemperatureAsync(string target, int mirek) => SetAsync(target, new LightState(Mirek: Math.Clamp(mirek, 153, 500)));

    async Task SetAsync(string target, LightState state)
    {
        await ActAsync(agent => agent.SetAsync(target, state, HomeLights.App));
        Applied = null;
        Changed?.Invoke();
    }

    async Task<bool> ActAsync(Func<LightsClient, Task<LightsResult>> action)
    {
        if (client is null) return false;
        Busy = true;
        Changed?.Invoke();
        try
        {
            Skipped = (await action(client)).Skipped;
            Error = null;
            return true;
        }
        catch (EngineException error)
        {
            Skipped = [];
            Error = error;
            return false;
        }
        finally { Busy = false; Changed?.Invoke(); }
    }

    /// <summary>
    /// Pairs a bridge the agent found. While it answers that its button was not pressed, nüün asks again every two
    /// seconds; the other lights stay usable meanwhile.
    /// </summary>
    public async Task PairAsync(string bridge, int attempts = 20, TimeSpan? every = null)
    {
        if (client is null || Pairing is not null) return;
        Pairing = bridge;
        Error = null;
        Changed?.Invoke();
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try { await client.PairAsync(bridge); break; }
                catch (EngineException error) when (error.Code == "link_button" && attempt < attempts) { }
                await Task.Delay(every ?? TimeSpan.FromSeconds(2));
            }
            await ReloadAsync();
        }
        catch (EngineException error) { Error = error; }
        finally { Pairing = null; Changed?.Invoke(); }
    }

    // ---------- Favourites and presets ----------

    /// <summary>
    /// A favourite of nüün. A scene of a bridge becomes a look of nüün that recalls it, because only looks can be one.
    /// </summary>
    public async Task ToggleFavoriteAsync(LightPreset preset)
    {
        if (client is null || Busy) return;
        var layer = LightsLayer.Of(HomeLights.App);
        if (await ReadAsync(layer) is not { } document) return;
        if (document["selection"] is not JsonObject selection) document["selection"] = selection = new JsonObject();
        var favorites = J.Strings(selection, "favorites").ToList();
        string id;
        if (preset.Look is { } look) id = look;
        else if ((favorites.FirstOrDefault(favorite => View?.Look(favorite)?.Scene == preset.Scene)
                  ?? HomeLights.LooksOf(document).Where(own => J.S(own, "scene") == preset.Scene).Select(own => J.S(own, "id")).FirstOrDefault()) is { } known) id = known;
        else
        {
            var taken = (View?.Ordered ?? []).Select(seen => seen.Id).Concat(HomeLights.LooksOf(document).Select(own => J.S(own, "id"))).ToHashSet();
            id = HomeLights.LookId("Escena " + preset.Title, taken);
            HomeLights.Upsert(document, new JsonObject { ["id"] = id, ["title"] = HomeLights.CleanTitle(preset.Title), ["scene"] = preset.Scene });
        }
        if (!favorites.Remove(id)) favorites.Add(id);
        selection["favorites"] = J.Array(favorites);
        await WriteAsync(layer, document);
    }

    /// <summary>The draft of a new preset, or of the look of the suite with that id as its file has it.</summary>
    public async Task<PresetDraft?> DraftAsync(string? editing)
    {
        if (await ReadAsync(LightsLayer.Suite) is not { } document) return null;
        var fixtures = Inventory?.Fixtures ?? [];
        if (editing is null)
            return new PresetDraft(null, "", null, null, fixtures.Where(fixture => fixture.State.On == true && !fixture.ReadOnly).Select(fixture => fixture.Id).ToList(), true);
        if (HomeLights.FindLook(document, editing) is not { } look) return null;
        var targets = J.Arr(look, "states").Select(state => J.S(state, "target")).Where(target => Inventory?.Fixture(target) is not null).ToList();
        return new PresetDraft(editing, J.S(look, "title"), Lights.Text(look, "color"), Lights.Text(look, "transition"), targets, false, Lights.Text(look, "scene"));
    }

    /// <summary>Saves a preset among the looks of the suite, which every app sees.</summary>
    public async Task<bool> SaveAsync(PresetDraft draft)
    {
        var title = HomeLights.CleanTitle(draft.Title);
        if (Inventory is not { } inventory || title.Length == 0 || await ReadAsync(LightsLayer.Suite) is not { } document) return false;
        var id = draft.Id ?? HomeLights.LookId(title, HomeLights.LooksOf(document).Select(other => J.S(other, "id")).ToHashSet());
        var look = J.Copy(HomeLights.FindLook(document, id)) as JsonObject ?? new JsonObject();
        look["id"] = id;
        look["title"] = title;
        Put("color", LightColor.Parse(draft.Color) is null ? null : draft.Color);
        Put("transition", draft.Transition);
        if (draft.Capture || (!look.ContainsKey("states") && !look.ContainsKey("scene")))
        {
            var states = HomeLights.Capture(inventory, draft.Fixtures.ToHashSet());
            if (states.Count == 0)
            {
                Fail(EngineException.FromClient("empty_state", ""));
                return false;
            }
            look["states"] = states;
            look.Remove("scene");
        }
        HomeLights.Upsert(document, look);
        return await WriteAsync(LightsLayer.Suite, document);

        void Put(string key, string? value)
        {
            if (value is null) look.Remove(key);
            else look[key] = value;
        }
    }

    public async Task<bool> DeleteAsync(string look)
    {
        if (await ReadAsync(LightsLayer.Suite) is not { } document) return false;
        if (Applied == "look:" + look) Applied = null;
        HomeLights.Remove(document, look);
        return await WriteAsync(LightsLayer.Suite, document);
    }

    /// <summary>A layer's file, or a new one. Null, with the reason in <see cref="Error"/>, when it is broken: nüün does not write over it.</summary>
    async Task<JsonObject?> ReadAsync(LightsLayer layer)
    {
        if (client is null) return null;
        try
        {
            var (document, problem) = await client.LibraryAsync(layer);
            if (problem is null) return document ?? (layer.App is null ? HomeLights.EmptySuite() : HomeLights.EmptyApp());
            Fail(EngineException.FromClient("invalid_library", problem));
        }
        catch (EngineException error) { Fail(error); }
        return null;
    }

    async Task<bool> WriteAsync(LightsLayer layer, JsonObject document)
    {
        if (client is null) return false;
        Busy = true;
        Changed?.Invoke();
        try
        {
            await client.WriteLibraryAsync(layer, document);
            Error = null;
            await LoadLooksAsync(default);
            return true;
        }
        catch (EngineException error) { Error = error; return false; }
        finally { Busy = false; Changed?.Invoke(); }
    }

    void Fail(EngineException error) { Error = error; Changed?.Invoke(); }
}
