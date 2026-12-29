using System.Text.Json;
using System.Text.Json.Nodes;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

/// <summary>What a light shows or should show (nu9ve-lights-v1 §3). Colour and temperature are one mode.</summary>
/// <param name="Brightness">0–100.</param>
/// <param name="Mirek">White temperature, 153–500.</param>
public sealed record LightState(bool? On = null, double? Brightness = null, (double X, double Y)? Xy = null, int? Mirek = null)
{
    public static readonly LightState None = new();

    public static LightState Read(JsonNode? node)
    {
        var xy = J.Arr(node, "xy");
        return new LightState(J.OptionalBool(node, "on"), Lights.Number(node, "brightness"),
            xy.Count == 2 ? (J.D(xy[0]), J.D(xy[1])) : null, Lights.Number(node, "mirek") is { } mirek ? (int)Math.Round(mirek) : null);
    }

    public JsonObject ToJson()
    {
        var json = new JsonObject();
        if (On is { } on) json["on"] = on;
        if (Brightness is { } brightness) json["brightness"] = brightness;
        if (Xy is { } xy) json["xy"] = new JsonArray(xy.X, xy.Y);
        if (Mirek is { } mirek) json["mirek"] = mirek;
        return json;
    }

    /// <summary>This state with only the fields <paramref name="change"/> brings.</summary>
    public LightState Merge(LightState change) => new(change.On ?? On, change.Brightness ?? Brightness,
        change.Xy ?? (change.Mirek is null ? Xy : null), change.Mirek ?? (change.Xy is null ? Mirek : null));
}

/// <param name="State">`paired`, `needs_pairing` or `unreachable`.</param>
public sealed record LightsBridge(string Id, string Brand, string State, string? Name);

public sealed record LightsFixture(string Id, string Brand, string Name, IReadOnlyList<string> Capabilities, string? Room, bool Reachable,
    LightState State, LightState? Expected, string? Preview, bool ReadOnly, string? ReadOnlyText)
{
    /// <summary>What to show: what the device said, with what is on its way.</summary>
    public LightState Shown => Expected is null ? State : State.Merge(Expected);

    public bool Can(string capability) => Capabilities.Contains(capability);

    /// <summary>Something can be sent to it now.</summary>
    public bool Writable => Reachable && !ReadOnly;

    /// <summary>The colour of <see cref="Shown"/>: the agent's while nothing is on its way.</summary>
    public string? ShownPreview => Expected is null ? Preview : LightColor.Preview(Shown, Capabilities);
}

public sealed record LightsGroup(string Id, string Name, IReadOnlyList<string> Members);

public sealed record LightsScene(string Id, string Name, string? Group, bool Active);

/// <summary>What the agent answers to `lights` (§2).</summary>
public sealed record LightsInventory(ulong Revision, IReadOnlyList<LightsBridge> Bridges, IReadOnlyList<LightsFixture> Fixtures,
    IReadOnlyList<LightsGroup> Groups, IReadOnlyList<LightsScene> Scenes, bool LocalNetworkRefused)
{
    public static readonly LightsInventory Empty = new(0, [], [], [], [], false);

    public LightsFixture? Fixture(string? id) => Fixtures.FirstOrDefault(fixture => fixture.Id == id);
    public LightsGroup? Group(string? id) => Groups.FirstOrDefault(group => group.Id == id);

    /// <summary>The name of a fixture or a group; its id when it is neither.</summary>
    public string NameOf(string target) => Fixture(target)?.Name ?? Group(target)?.Name ?? target;

    public static LightsInventory Read(JsonNode? node) => new(
        Lights.Sequence(node, "revision"),
        J.Arr(node, "bridges").Select(bridge => new LightsBridge(J.S(bridge, "id"), J.S(bridge, "brand"), J.S(bridge, "state"), Lights.Text(bridge, "name"))).ToList(),
        J.Arr(node, "fixtures").Select(fixture => ReadFixture(fixture)).ToList(),
        J.Arr(node, "groups").Select(group => new LightsGroup(J.S(group, "id"), J.S(group, "name"), J.Strings(group, "members"))).ToList(),
        J.Arr(node, "scenes").Select(scene => new LightsScene(J.S(scene, "id"), J.S(scene, "name"), Lights.Text(scene, "group"), J.B(scene, "active"))).ToList(),
        J.Arr(node, "protocols").Any(protocol => J.S(protocol, "error", "code") == "local_network"));

    static LightsFixture ReadFixture(JsonNode? node) => new(J.S(node, "id"), J.S(node, "brand"), J.S(node, "name"),
        J.Strings(node, "capabilities"), Lights.Text(node, "room"), J.B(node, "reachable"), LightState.Read(J.At(node, "state")),
        J.At(node, "expected") is JsonObject expected ? LightState.Read(expected) : null, Lights.Text(node, "preview"),
        J.OptionalBool(node, "writable") == false || J.B(node, "needs_klap"), Lights.Text(node, "read_only", "message"));
}

public sealed record LightsTransition(string Id, string Title, int Milliseconds);

public sealed record LightsLookState(string Target, LightState State);

/// <summary>A look as an app sees it (§4).</summary>
/// <param name="Layer">`suite` or `app`.</param>
/// <param name="Scene">The scene of a bridge it recalls, if it is one.</param>
public sealed record LightsLook(string Id, string Title, string Layer, string? Color, string? Transition, string? Scene, IReadOnlyList<LightsLookState> States)
{
    public static LightsLook Read(JsonNode? node) => new(J.S(node, "id"), J.S(node, "title"), J.S(node, "layer"),
        Lights.Text(node, "color"), Lights.Text(node, "transition"), Lights.Text(node, "scene"),
        J.Arr(node, "states").Select(state => new LightsLookState(J.S(state, "target"), LightState.Read(J.At(state, "state")))).ToList());
}

/// <summary>`lights_looks` (§5): what nüün shows, in its order.</summary>
public sealed record LightsView(IReadOnlyList<string> Favorites, IReadOnlyList<string> Own, IReadOnlyList<string> Chosen, IReadOnlyList<string> Suite,
    IReadOnlyList<LightsLook> Looks, IReadOnlyList<LightsTransition> Transitions)
{
    public LightsLook? Look(string? id) => Looks.FirstOrDefault(look => look.Id == id);

    /// <summary>The favourites, then the app's own, the ones it chose of the suite and the rest of the suite.</summary>
    public IEnumerable<LightsLook> Ordered => Favorites.Concat(Own).Concat(Chosen).Concat(Suite).Select(id => Look(id)).OfType<LightsLook>();

    public static LightsView Read(JsonNode? node) => new(J.Strings(node, "favorites"), J.Strings(node, "own"), J.Strings(node, "chosen"), J.Strings(node, "suite"),
        J.Arr(node, "looks").Select(look => LightsLook.Read(look)).ToList(), ReadTransitions(node));

    public static IReadOnlyList<LightsTransition> ReadTransitions(JsonNode? node) =>
        J.Arr(node, "transitions").Select(item => new LightsTransition(J.S(item, "id"), J.S(item, "title"), J.I(item, "ms"))).ToList();
}

/// <summary>What a command did not touch (§8): shown as it is, never as changed.</summary>
public sealed record LightsSkip(string Target, string Reason, string? Message);

/// <summary>What the agent sent, and what it did not.</summary>
public sealed record LightsResult(IReadOnlyList<LightsSkip> Skipped)
{
    public static LightsResult Read(JsonNode? node) => new(
        J.Arr(node, "skipped").Select(skip => new LightsSkip(J.S(skip, "target"), J.S(skip, "reason"), Lights.Text(skip, "message"))).ToList());
}

/// <summary>One event (§8): `state`, `bridge`, `inventory`, `library`, `look`, `released` or `failed`.</summary>
/// <param name="Expected">The state is what was sent, not what the device confirmed.</param>
/// <param name="PreviewSent">The agent sent the colour, even if it is «off» (null): since 0.6.4.</param>
public sealed record LightsEvent(ulong Seq, string Type, string? Fixture, LightState? State, bool? Reachable, bool Expected,
    string? Bridge, string? BridgeState, string? Scene, string? Target, string? Code, string? Preview, bool PreviewSent)
{
    public static LightsEvent Read(JsonNode? node) => new(Lights.Sequence(node, "seq"), J.S(node, "type"), Lights.Text(node, "fixture"),
        J.At(node, "state") is JsonObject state ? LightState.Read(state) : null, J.OptionalBool(node, "reachable"), J.B(node, "expected"),
        Lights.Text(node, "bridge"), Lights.Text(node, "bridge_state"), Lights.Text(node, "scene"), Lights.Text(node, "target"),
        Lights.Text(node, "code"), Lights.Text(node, "preview"), node is JsonObject map && map.ContainsKey("preview"));
}

public sealed record LightsEvents(ulong Revision, bool Reset, IReadOnlyList<LightsEvent> Events)
{
    public static LightsEvents Read(JsonNode? node) => new(Lights.Sequence(node, "revision"), J.B(node, "reset"),
        J.Arr(node, "events").Select(item => LightsEvent.Read(item)).ToList());
}

/// <summary>Reads what the answers of the lights leave out.</summary>
static class Lights
{
    public static string? Text(JsonNode? node, params string[] path) => J.S(node, path) is { Length: > 0 } text ? text : null;

    public static double? Number(JsonNode? node, string key) =>
        J.At(node, key) is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? J.D(value) : null;

    public static ulong Sequence(JsonNode? node, string key)
    {
        var number = J.D(node, key);
        return number > 0 ? (ulong)number : 0;
    }
}

/// <summary>Colours between the lights (CIE xy, mirek) and the screen (`#rrggbb`), as the agent works them out.</summary>
public static class LightColor
{
    /// <summary>The approximate colour of a state; null when it is off. White without a temperature is warm.</summary>
    public static string? Preview(LightState state, IReadOnlyList<string> capabilities)
    {
        if (state.On != true) return null;
        if (state.Xy is { } xy) return Hex(FromXy(xy.X, xy.Y));
        if (state.Mirek is { } mirek) return Hex(FromMirek(mirek));
        return capabilities.Contains("switch") && !capabilities.Contains("brightness") ? "#ffd68a" : "#ffe2b5";
    }

    public static string Hex((double R, double G, double B) color)
    {
        static int Byte(double value) => (int)Math.Round(Math.Clamp(value, 0, 1) * 255, MidpointRounding.AwayFromZero);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"#{Byte(color.R):x2}{Byte(color.G):x2}{Byte(color.B):x2}");
    }

    public static (double R, double G, double B)? Parse(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#'
            || !uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var value))
            return null;
        return ((value >> 16 & 0xff) / 255.0, (value >> 8 & 0xff) / 255.0, (value & 0xff) / 255.0);
    }

    /// <summary>sRGB (0–1) to CIE xy with the matrix Hue documents; black gives the white point.</summary>
    public static (double X, double Y) ToXy(double red, double green, double blue)
    {
        static double Linear(double c) => c > 0.04045 ? Math.Pow((c + 0.055) / 1.055, 2.4) : c / 12.92;
        double r = Linear(red), g = Linear(green), b = Linear(blue);
        var x = r * 0.664511 + g * 0.154324 + b * 0.162028;
        var y = r * 0.283881 + g * 0.668433 + b * 0.047685;
        var z = r * 0.000088 + g * 0.072310 + b * 0.986039;
        var sum = x + y + z;
        return sum > 0 ? (Math.Round(x / sum, 4), Math.Round(y / sum, 4)) : (0.3127, 0.3290);
    }

    public static (double R, double G, double B) FromXy(double x, double y)
    {
        if (y <= 0) return (1, 1, 1);
        double bigX = x / y, bigZ = (1 - x - y) / y;
        var red = Math.Max(0, 3.2406 * bigX - 1.5372 - 0.4986 * bigZ);
        var green = Math.Max(0, -0.9689 * bigX + 1.8758 + 0.0415 * bigZ);
        var blue = Math.Max(0, 0.0557 * bigX - 0.2040 + 1.0570 * bigZ);
        var top = Math.Max(Math.Max(red, green), Math.Max(blue, 1e-9));
        double Gamma(double channel)
        {
            var value = channel / top;
            return value <= 0.0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055;
        }
        return (Gamma(red), Gamma(green), Gamma(blue));
    }

    /// <summary>A white temperature by the usual black body fit.</summary>
    public static (double R, double G, double B) FromMirek(int mirek)
    {
        var t = 1_000_000.0 / Math.Clamp(mirek, 153, 500) / 100;
        var r = t <= 66 ? 1 : Math.Clamp(329.698727446 * Math.Pow(t - 60, -0.1332047592) / 255, 0, 1);
        var g = t <= 66 ? Math.Clamp((99.4708025861 * Math.Log(t) - 161.1195681661) / 255, 0, 1)
            : Math.Clamp(288.1221695283 * Math.Pow(t - 60, -0.0755148492) / 255, 0, 1);
        var b = t >= 66 ? 1 : t <= 19 ? 0 : Math.Clamp((138.5177312231 * Math.Log(t - 10) - 305.0447927307) / 255, 0, 1);
        return (r, g, b);
    }
}
