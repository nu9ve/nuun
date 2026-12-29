using System.Text.Json;
using System.Text.Json.Nodes;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

/// <summary>One line of a map: a control of the model, or a raw address, and the action it asks its app for.</summary>
public sealed record ControllerMapping(string? Control, MidiAddress? Key, string Action, string? Argument)
{
    /// <summary>What it points at, to find it twice in a map; null when it points at nothing.</summary>
    public string? Target => Control ?? Key?.Label;
}

/// <summary>What an app's map says of one device.</summary>
/// <param name="Match">Part of the port's name, ignoring case.</param>
/// <param name="Recording">`modes.recording`: what its controls do while somebody records.</param>
/// <param name="Zones">The controls the app keeps without having the page.</param>
public sealed record ControllerDeviceMap(string Match, string? Profile, IReadOnlyList<ControllerMapping> Mappings,
    IReadOnlyList<ControllerMapping> Recording, IReadOnlyList<string> Zones);

/// <summary>An app's map (nu9ve-controller-map-v1 §3 with the zones and modes of nu9ve-surface-v1 §6).</summary>
public sealed record ControllerMapFile(bool Enabled, IReadOnlyList<ControllerDeviceMap> Devices)
{
    static readonly HashSet<string> Colors = [.. SuitePage.Colors];

    /// <summary>The map in <paramref name="json"/>; <see cref="FormatException"/> when the agent would not read it either.</summary>
    public static ControllerMapFile Parse(string json)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException error) { throw new FormatException(error.Message, error); }
        if (node is not JsonObject) throw new FormatException("not an object");
        if (J.D(node, "schemaVersion") != 1) throw new FormatException("unsupported controller map version");
        if (J.OptionalBool(node, "enabled") is not { } enabled) throw new FormatException("enabled is missing");
        return new ControllerMapFile(enabled, Items(node, "devices", required: false).Select(Device).ToList());
    }

    static ControllerDeviceMap Device(JsonNode? node)
    {
        if (J.S(node, "match") is not { Length: > 0 } match) throw new FormatException("a device has no match");
        var recording = J.At(node, "modes", "recording");
        return new ControllerDeviceMap(match, J.S(node, "profile") is { Length: > 0 } profile ? profile : null,
            Items(node, "mappings", required: true).Select(Mapping).ToList(),
            recording is null ? [] : Items(recording, "mappings", required: true).Select(Mapping).ToList(),
            Items(node, "zones", required: false).SelectMany(zone => Zone(zone)).Distinct().ToList());
    }

    static IReadOnlyList<string> Zone(JsonNode? node) =>
        J.S(node, "when") is "always" or "recording" ? J.Strings(node, "controls") : throw new FormatException("an unknown zone");

    static ControllerMapping Mapping(JsonNode? node)
    {
        if (J.S(node, "action") is not { Length: > 0 } action) throw new FormatException("a mapping has no action");
        var key = J.At(node, "key") is { } raw ? MidiAddress.Read(raw) ?? throw new FormatException("an invalid MIDI address") : null;
        if (J.At(node, "color") is { } color && !Colors.Contains(J.S(color))) throw new FormatException("an unknown color");
        var argument = J.At(node, "argument");
        if (argument is not (null or JsonObject) && argument.GetValueKind() != JsonValueKind.String) throw new FormatException("an invalid argument");
        return new ControllerMapping(J.S(node, "control") is { Length: > 0 } control ? control : null, key, action,
            argument is JsonValue ? J.S(argument) : null);
    }

    static IReadOnlyList<JsonNode?> Items(JsonNode? node, string key, bool required) => J.At(node, key) switch
    {
        JsonArray array => array.ToList(),
        null when !required => [],
        _ => throw new FormatException($"{key} is not a list"),
    };
}

public enum ControllerConflictKind
{
    /// <summary>Two apps keep the same control. The one that records wins; if none does, the first one connected.</summary>
    Zone,
    /// <summary>A map gives an action to the control the suite keeps to change page: the agent ignores it.</summary>
    Reserved,
    /// <summary>A map names a control twice: the first one counts.</summary>
    Repeated,
    /// <summary>A map that does not read: the agent skips it.</summary>
    Unreadable,
}

/// <summary>One `controllers\&lt;profile&gt;\&lt;app&gt;.json`.</summary>
/// <param name="Profile">`_` without a person's profile, else its id (nu9ve-profile-v1).</param>
/// <param name="File">Null when it does not read.</param>
public sealed record ControllerMapEntry(string Profile, string App, ControllerMapFile? File);

/// <summary>What clashes, before saying who wins.</summary>
public sealed record ControllerClash(ControllerConflictKind Kind, string Profile, string? Device, string? Control, IReadOnlyList<string> Apps);

/// <summary>
/// Every app's map on this machine as the agent reads them, and what clashes between them (`SurfaceMaps` of the core).
/// It only reads: each app writes its own map, and nüün never another's.
/// </summary>
/// <param name="PageControls">`suite.json`: the page control the person chose for a device, null for none.</param>
public sealed record ControllerMaps(IReadOnlyList<ControllerMapEntry> Entries, IReadOnlyList<(string Match, string? Control)> PageControls)
{
    const long MaxBytes = 1024 * 1024;

    /// <summary>Reads the folder; one that does not exist has no maps.</summary>
    public static ControllerMaps Read(string folder)
    {
        var entries = new List<ControllerMapEntry>();
        foreach (var directory in List(() => Directory.GetDirectories(folder)))
        {
            var profile = Path.GetFileName(directory);
            if (profile != "_" && !SuiteFolders.IsName(profile)) continue;
            foreach (var path in List(() => Directory.GetFiles(directory, "*.json")))
            {
                var app = Path.GetFileNameWithoutExtension(path);
                if (!SuiteFolders.IsName(app)) continue;
                ControllerMapFile? file = null;
                try
                {
                    if (new FileInfo(path).Length <= MaxBytes) file = ControllerMapFile.Parse(File.ReadAllText(path));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException) { }
                entries.Add(new ControllerMapEntry(profile, app, file));
            }
        }
        return new ControllerMaps(entries, ReadPageControls(folder));
    }

    static List<(string, string?)> ReadPageControls(string folder)
    {
        var found = new List<(string, string?)>();
        try
        {
            var suite = JsonNode.Parse(File.ReadAllText(SuitePage.FileIn(folder)));
            foreach (var device in J.Arr(suite, "devices"))
                if (device is JsonObject map && map.ContainsKey("pageControl") && J.S(map, "match") is { Length: > 0 } match)
                    found.Add((match, J.S(map, "pageControl") is { Length: > 0 } control ? control : null));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return found;
    }

    static IEnumerable<string> List(Func<string[]> read)
    {
        try { return read().Order(StringComparer.Ordinal); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The page control of a device: the person's choice first, else its model's.</summary>
    public string? PageControl(ControllerDeviceMap device, IReadOnlyList<MidiProfile> profiles)
    {
        foreach (var (match, control) in PageControls)
            if (Overlap(match, device.Match)) return control;
        return MidiProfile.Find(profiles, device.Profile)?.PageControl;
    }

    /// <summary>Two matches can name the same port when one contains the other.</summary>
    public static bool Overlap(string a, string b) =>
        a.Contains(b, StringComparison.OrdinalIgnoreCase) || b.Contains(a, StringComparison.OrdinalIgnoreCase);

    /// <summary>What clashes, by person's profile: maps of different profiles are never active together.</summary>
    public IReadOnlyList<ControllerClash> Clashes(IReadOnlyList<MidiProfile> profiles)
    {
        var found = Entries.Where(entry => entry.File is null)
            .Select(entry => new ControllerClash(ControllerConflictKind.Unreadable, entry.Profile, null, null, [entry.App])).ToList();
        var claims = new List<(string Profile, string Device, string Control, List<string> Apps)>();
        foreach (var entry in Entries)
        {
            foreach (var device in entry.File?.Devices ?? [])
            {
                var model = MidiProfile.Find(profiles, device.Profile);
                foreach (var twice in device.Mappings.Select(mapping => mapping.Target).OfType<string>().GroupBy(target => target).Where(group => group.Count() > 1))
                    found.Add(new ControllerClash(ControllerConflictKind.Repeated, entry.Profile, device.Match, twice.Key, [entry.App]));
                if (PageControl(device, profiles) is { } reserved && device.Mappings.Any(mapping => mapping.Control == reserved
                        || (mapping.Key is { } key && model?.Control(key)?.Id == reserved)))
                    found.Add(new ControllerClash(ControllerConflictKind.Reserved, entry.Profile, device.Match, reserved, [entry.App]));
                foreach (var control in device.Zones)
                {
                    var claim = claims.FirstOrDefault(other => other.Profile == entry.Profile && other.Control == control && Overlap(other.Device, device.Match));
                    if (claim.Apps is null) claims.Add((entry.Profile, device.Match, control, [entry.App]));
                    else if (!claim.Apps.Contains(entry.App)) claim.Apps.Add(entry.App);
                }
            }
        }
        found.AddRange(claims.Where(claim => claim.Apps.Count > 1)
            .OrderBy(claim => claim.Profile, StringComparer.Ordinal).ThenBy(claim => claim.Device, StringComparer.Ordinal).ThenBy(claim => claim.Control, StringComparer.Ordinal)
            .Select(claim => new ControllerClash(ControllerConflictKind.Zone, claim.Profile, claim.Device, claim.Control,
                claim.Apps.Order(StringComparer.Ordinal).ToList())));
        return found;
    }
}
