using System.Text.Json;
using System.Text.Json.Nodes;
using Nuun.Core.Library;
using Nuun.Core.Localization;

namespace Nuun.Core.Suite;

/// <summary>Which of nüün's screens the person has in front, for the controller.</summary>
public enum SurfaceScreen
{
    /// <summary>Inicio, with its «Poner al día» list on the pads.</summary>
    Home,
    /// <summary>A run of «Poner al día», with a step to take.</summary>
    Run,
    /// <summary>Anything else, or no window on screen.</summary>
    Other,
}

public enum SurfacePhase { Idle, Running, Finishing, Failed }

/// <summary>What the green button can do now: nothing, draw attention to what is missing, or go on.</summary>
public enum SurfaceAdvance { Off, Blocked, Ready }

/// <summary>A pending row on the grid: bright when checked, dim when not, dim red when blocked.</summary>
public sealed record PendingPad(string Id, string Color, bool Checked, bool Blocked);

/// <summary>
/// What nüün's buttons and effects mean on the suite's Launchpad, as a pure function of its state (`CatchupCycle` on
/// Mac): «Poner al día» opens with `pad-1-8`; with a run open, green (`pad-8-8`) takes the next step and red
/// (`pad-8-1`) goes back, closes or stops; rows 3 to 6 are the pending rows, 32 to a page.
/// </summary>
public sealed record CatchUpCycle
{
    public const string Start = "catchup.start", Confirm = "nuun.confirm", Cancel = "nuun.cancel", Resize = "nuun.window.resize";
    /// <summary>The Mac's names of the arrows: over the pending rows they turn their page.</summary>
    public const string Previous = "nuun.sources.previous", Next = "nuun.sources.next";
    public const string StartPad = "pad-1-8", ConfirmPad = "pad-8-8", CancelPad = "pad-8-1";
    public const int PageSize = 32;

    public static string Pending(int slot) => $"nuun.pending.{slot + 1}";
    /// <summary>The pad of a slot: rows 3 to 6, in the list's order.</summary>
    public static string PendingControl(int slot) => $"pad-{3 + slot / 8}-{1 + slot % 8}";

    public SurfaceScreen Screen { get; init; } = SurfaceScreen.Other;
    public SurfacePhase Phase { get; init; }
    /// <summary>0–1, in steps of 0.05 so a busy record does not send an effect at every read.</summary>
    public double Progress { get; init; }
    /// <summary>What «Poner al día» would take now.</summary>
    public int Count { get; init; }
    /// <summary>Another operation runs: nothing can be opened and green waits.</summary>
    public bool Busy { get; init; }
    public SurfaceAdvance Advance { get; init; }
    public IReadOnlyList<PendingPad> Pads { get; init; } = [];
    public int Page { get; init; }
    /// <summary>A blocked pad that was pressed: it flashes for a moment.</summary>
    public string? Warned { get; init; }
    public string Color { get; init; } = "cyan";
    public string? Rgb { get; init; }

    public int Pages => Math.Max(1, (Pads.Count + PageSize - 1) / PageSize);
    public IReadOnlyList<PendingPad> Shown => Pads.Skip(Page * PageSize).Take(PageSize).ToList();
    bool Waits => !Busy && Phase != SurfacePhase.Running;
    public bool CanConfirm => Screen == SurfaceScreen.Run && Waits && Advance != SurfaceAdvance.Off;
    /// <summary>Red: back in a run, «Detener» while it applies, and at Inicio nüün goes down.</summary>
    public bool CanCancel => Screen == SurfaceScreen.Run || (Screen == SurfaceScreen.Home && Waits && Phase == SurfacePhase.Idle);
    public bool CanStart => Screen == SurfaceScreen.Home && Waits && Phase == SurfacePhase.Idle;
    public bool CanResize => Screen != SurfaceScreen.Other && Waits;
    bool PadsLive => Screen != SurfaceScreen.Other && Waits;

    /// <summary>The value rounded as <see cref="Progress"/> keeps it.</summary>
    public static double Step(double fraction) => Math.Round(Math.Clamp(fraction, 0, 1) * 20) / 20;

    public IReadOnlyList<SurfaceState> States
    {
        get
        {
            var list = new List<SurfaceState>
            {
                StartState(),
                Phase == SurfacePhase.Failed && Screen == SurfaceScreen.Run ? new SurfaceState(Confirm, "warning")
                    : CanConfirm ? new SurfaceState(Confirm, "available", new SurfaceLight("green", Dim: Advance == SurfaceAdvance.Blocked)) : SurfaceState.Off(Confirm),
                // While it applies, red stops it: it pulses. At Inicio it waits, dim.
                CanCancel ? new SurfaceState(Cancel, "available", new SurfaceLight("red", Dim: Screen == SurfaceScreen.Home, Motion: Phase == SurfacePhase.Running ? "pulse" : "solid"))
                    : SurfaceState.Off(Cancel),
                CanResize ? new SurfaceState(Resize, "available", new SurfaceLight(Color, Dim: true, Rgb: Rgb)) : SurfaceState.Off(Resize),
                Arrow(Previous, Page > 0),
                Arrow(Next, Page + 1 < Pages),
            };
            var shown = Shown;
            for (var slot = 0; slot < PageSize; slot++)
                list.Add(PadsLive && slot < shown.Count ? PadState(Pending(slot), shown[slot]) : SurfaceState.Off(Pending(slot)));
            return list;
        }
    }

    SurfaceState StartState() => Screen != SurfaceScreen.Home ? SurfaceState.Off(Start) : Phase switch
    {
        SurfacePhase.Running => new SurfaceState(Start, "active", new SurfaceLight(Color, Rgb: Rgb)),
        SurfacePhase.Failed => new SurfaceState(Start, "warning"),
        _ when Busy => SurfaceState.Off(Start),
        _ => new SurfaceState(Start, "available", new SurfaceLight(Color, Dim: true, Motion: Count > 0 && Phase == SurfacePhase.Idle ? "pulse" : "solid", Rgb: Rgb)),
    };

    SurfaceState Arrow(string action, bool more) => PadsLive && Pages > 1
        ? new SurfaceState(action, "available", new SurfaceLight(Color, Dim: !more, Rgb: Rgb)) : SurfaceState.Off(action);

    SurfaceState PadState(string action, PendingPad pad) =>
        pad.Id == Warned ? new SurfaceState(action, "warning", new SurfaceLight("orange", Motion: "flash"))
        : pad.Blocked ? new SurfaceState(action, "available", new SurfaceLight("red", Dim: true))
        : new SurfaceState(action, pad.Checked ? "active" : "available", new SurfaceLight(pad.Color, Dim: !pad.Checked));

    /// <summary>The effects that last while this is so; the moments are <see cref="Burst"/> and <see cref="Finish"/>.</summary>
    public IReadOnlyList<SurfaceEffect> Effects
    {
        get
        {
            if (Phase == SurfacePhase.Running && Screen != SurfaceScreen.Other)
                return [new SurfaceEffect("catchup.glow", "glow", Anchor, "all", Color, Rgb, Level: Math.Round((0.1 + 0.5 * Progress) * 20) / 20)];
            if (Screen == SurfaceScreen.Home && Waits && Phase == SurfacePhase.Idle && Count > 0)
                return [new SurfaceEffect("catchup", "particles", StartPad, "ring", Color, Rgb, Energy: Math.Min(1, 0.2 + Count / 40.0))];
            if (Screen != SurfaceScreen.Run || !Waits) return [];
            var red = new SurfaceEffect("cancel.sparks", "particles", CancelPad, "ring", "red", Energy: 0.2);
            return Advance != SurfaceAdvance.Ready ? [red]
                : [new SurfaceEffect("confirm.sparks", "particles", ConfirmPad, "ring", "green", Energy: 0.35), red];
        }
    }

    string Anchor => Screen == SurfaceScreen.Run ? ConfirmPad : StartPad;
    public SurfaceEffect Burst => new("catchup.burst", "burst", Anchor, "all", Color, Rgb, Once: true);
    public SurfaceEffect Finish => new("catchup.done", "finish", Anchor, "all", Color, Rgb, Once: true);
    public static SurfaceEffect Press(string pad, string color) => new("step.burst", "burst", pad, "all", color, Once: true);

    public static IReadOnlyList<SurfaceItem> Catalog(string color) =>
    [
        new(Start, Loc.T("Poner al día"), Loc.T("Inicio"), color),
        new(Confirm, Loc.T("Siguiente paso / Terminar"), Loc.T("Pantalla"), "green"),
        new(Cancel, Loc.T("Atrás, cerrar o pausar"), Loc.T("Pantalla"), "red"),
        new(Resize, Loc.T("Cambiar tamaño de ventana"), Loc.T("Pantalla"), "cyan"),
        new(Previous, Loc.T("Pendientes anteriores"), Loc.T("Poner al día"), "cyan"),
        new(Next, Loc.T("Pendientes siguientes"), Loc.T("Poner al día"), "cyan"),
        .. Enumerable.Range(0, PageSize).Select(slot => new SurfaceItem(Pending(slot), Loc.F("Pendiente {0}", slot + 1), Loc.T("Poner al día"), "white")),
    ];

    /// <summary>The closest of the nine to an exact colour (`MIDIColor.nearest`).</summary>
    public static string Nearest(double red, double green, double blue)
    {
        var high = Math.Max(red, Math.Max(green, blue));
        var chroma = high - Math.Min(red, Math.Min(green, blue));
        if (high <= 0 || chroma / high < 0.25) return "white";
        var hue = high == red ? (green - blue) / chroma : high == green ? (blue - red) / chroma + 2 : (red - green) / chroma + 4;
        hue = (hue * 60 % 360 + 360) % 360;
        (double Hue, string Name)[] named = [(0, "red"), (30, "orange"), (60, "yellow"), (120, "green"), (180, "cyan"), (230, "blue"), (275, "purple"), (320, "pink"), (360, "red")];
        return named.MinBy(color => Math.Abs(color.Hue - hue)).Name;
    }
}

/// <summary>
/// nüün's own map, `controllers\_\nuun.json` (nu9ve-controller-map-v1 §3): written the first time with its factory
/// buttons, then the person's. A map that does not read is kept and never written over.
/// </summary>
public sealed class CatchUpMap
{
    const string Launchpad = "novation-launchpad-pro";

    readonly string path;
    JsonObject document;

    CatchUpMap(string path, JsonObject document) => (this.path, this.document) = (path, document);

    public static string FileIn(string controllers) => Path.Combine(controllers, "_", HomeLights.App + ".json");

    /// <summary>On, so the agent gives nüün its buttons.</summary>
    public bool Enabled => J.B(document, "enabled");

    static IEnumerable<(string Control, string Action)> Factory =>
    [
        (CatchUpCycle.StartPad, CatchUpCycle.Start), (CatchUpCycle.ConfirmPad, CatchUpCycle.Confirm), (CatchUpCycle.CancelPad, CatchUpCycle.Cancel),
        ("pad-1-1", CatchUpCycle.Resize), ("pad-2-7", CatchUpCycle.Previous), ("pad-2-8", CatchUpCycle.Next),
        .. Enumerable.Range(0, CatchUpCycle.PageSize).Select(slot => (CatchUpCycle.PendingControl(slot), CatchUpCycle.Pending(slot))),
    ];

    /// <summary>Reads it, or writes the factory one. Null, with why in <paramref name="problem"/>, when it cannot.</summary>
    public static CatchUpMap? Open(string controllers, out string? problem)
    {
        problem = null;
        var path = FileIn(controllers);
        try
        {
            if (!File.Exists(path))
            {
                var fresh = new CatchUpMap(path, NewDocument());
                fresh.Save();
                return fresh;
            }
            var text = File.ReadAllText(path);
            ControllerMapFile.Parse(text);
            var map = new CatchUpMap(path, JsonNode.Parse(text)!.AsObject());
            if (AddMissing(map.document)) map.Save();
            return map;
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
        {
            problem = Loc.F("No se pudo leer {0}; se conserva y no se escribe.", Path.GetFileName(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problem = error.Message; }
        return null;
    }

    /// <summary>Turns nüün's buttons on or off; the rest of the map stays. The problem, or null.</summary>
    public string? SetEnabled(bool on)
    {
        var before = document;
        document = document.DeepClone().AsObject();
        document["enabled"] = on;
        try { Save(); return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            document = before;
            return error.Message;
        }
    }

    void Save() => SuitePage.ReplaceFile(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

    static JsonObject NewDocument()
    {
        var mappings = new JsonArray();
        foreach (var (control, action) in Factory) mappings.Add((JsonNode)Mapping(control, action));
        return new JsonObject
        {
            ["schemaVersion"] = 1, ["enabled"] = true,
            ["devices"] = new JsonArray(new JsonObject { ["match"] = "Launchpad Pro", ["profile"] = Launchpad, ["mappings"] = mappings }),
        };
    }

    static JsonObject Mapping(string control, string action) => new() { ["control"] = control, ["action"] = action };

    /// <summary>
    /// A map from before some of the buttons gets them, only where the action has no control and the control is free, by
    /// its name or its address: what the person placed is never moved. True when it added something.
    /// </summary>
    internal static bool AddMissing(JsonObject document)
    {
        var profile = MidiProfile.Find(MidiProfile.Bundled, Launchpad);
        var changed = false;
        foreach (var device in J.Arr(document, "devices").Where(device => J.S(device, "profile") == Launchpad))
        {
            if (device?["mappings"] is not JsonArray mappings) continue;
            foreach (var (control, action) in Factory)
            {
                var address = profile?.Control(control)?.Address;
                if (mappings.Any(mapping => J.S(mapping, "action") == action || J.S(mapping, "control") == control
                        || (address is not null && J.At(mapping, "key") is { } key && MidiAddress.Read(key) == address))) continue;
                mappings.Add((JsonNode)Mapping(control, action));
                changed = true;
            }
        }
        return changed;
    }
}
