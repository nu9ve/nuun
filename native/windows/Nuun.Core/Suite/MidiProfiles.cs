using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

/// <summary>A raw MIDI address, with the channel from 1 as manuals write it.</summary>
/// <param name="Kind">`note`, `cc` or `pitchBend`.</param>
public sealed record MidiAddress(string Kind, int Channel, int Number)
{
    public string Label => Kind switch
    {
        "note" => string.Create(CultureInfo.InvariantCulture, $"CH {Channel} · NOTE 0x{Number:X2}"),
        "cc" => string.Create(CultureInfo.InvariantCulture, $"CH {Channel} · CC 0x{Number:X2}"),
        _ => string.Create(CultureInfo.InvariantCulture, $"CH {Channel} · PITCH BEND"),
    };

    /// <summary>The address of <paramref name="node"/>, or null when it is not one.</summary>
    public static MidiAddress? Read(JsonNode? node)
    {
        var kind = J.S(node, "kind");
        if (kind is not ("note" or "cc" or "pitchBend") || Number7(J.At(node, "number")) is not { } number) return null;
        var channel = J.D(node, "channel");
        return channel is >= 1 and <= 16 && channel == Math.Floor(channel) ? new MidiAddress(kind, (int)channel, number) : null;
    }

    /// <summary>A number of 0–127, or its hexadecimal text (`"0x5B"`).</summary>
    static int? Number7(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.GetValueKind() == JsonValueKind.Number)
        {
            var number = J.D(value);
            return number is >= 0 and <= 127 && number == Math.Floor(number) ? (int)number : null;
        }
        var text = J.S(value).Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        return int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex) && hex is >= 0 and <= 127 ? hex : null;
    }
}

/// <summary>One control of a model, with its place on the device's face.</summary>
/// <param name="Grid">Column and row from the top left; null when the profile does not say.</param>
/// <param name="MirrorOf">The control this one repeats.</param>
public sealed record MidiControl(string Id, string Label, MidiAddress Address, (int Column, int Row)? Grid, string? MirrorOf);

/// <summary>
/// A model of controller as the core describes it (nu9ve-controller-map-v1 §1, `data/midi`): its controls, its face and
/// the control the suite keeps to change page. nüün only draws with it: the agent is who talks MIDI.
/// </summary>
public sealed record MidiProfile(string Id, string Name, (int Columns, int Rows)? Layout, string? PageControl, IReadOnlyList<MidiControl> Controls)
{
    static readonly Lazy<IReadOnlyList<MidiProfile>> bundled = new(ReadBundled);

    /// <summary>The models the core knows, embedded with nüün.</summary>
    public static IReadOnlyList<MidiProfile> Bundled => bundled.Value;

    public static MidiProfile? Find(IEnumerable<MidiProfile> profiles, string? id) =>
        id is null ? null : profiles.FirstOrDefault(profile => profile.Id == id);

    public MidiControl? Control(string id) => Controls.FirstOrDefault(control => control.Id == id);

    public MidiControl? Control(MidiAddress address) => Controls.FirstOrDefault(control => control.Address == address);

    /// <summary>The control a mirror repeats; itself otherwise.</summary>
    public MidiControl Primary(MidiControl control) => control.MirrorOf is { } id ? Control(id) ?? control : control;

    /// <summary>Null when it is not a profile.</summary>
    public static MidiProfile? Parse(string json)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException) { return null; }
        if (J.S(node, "id") is not { Length: > 0 } id) return null;
        var controls = new List<MidiControl>();
        foreach (var raw in J.Arr(node, "controls"))
        {
            if (J.S(raw, "id") is not { Length: > 0 } control || MidiAddress.Read(raw) is not { } address) return null;
            controls.Add(new MidiControl(control, J.S(raw, "label"), address, Pair(J.Arr(raw, "grid")),
                J.S(raw, "mirrorOf") is { Length: > 0 } mirror ? mirror : null));
        }
        return new MidiProfile(id, J.S(node, "name"), Pair(J.Arr(node, "layout")),
            J.S(node, "pageControl") is { Length: > 0 } page ? page : null, controls);
    }

    static (int, int)? Pair(IReadOnlyList<JsonNode?> values) => values.Count == 2 ? (J.I(values[0]), J.I(values[1])) : null;

    static List<MidiProfile> ReadBundled()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var found = new List<MidiProfile>();
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Nuun.Core.Midi.", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var reader = new StreamReader(stream);
            if (Parse(reader.ReadToEnd()) is { } profile) found.Add(profile);
        }
        return found;
    }
}
