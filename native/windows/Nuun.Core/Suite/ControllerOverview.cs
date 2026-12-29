namespace Nuun.Core.Suite;

/// <summary>What one app does with a control.</summary>
/// <param name="WhileRecording">Only while somebody records.</param>
/// <param name="Disabled">Its map is off, so the agent does not use it.</param>
public sealed record ControlUse(string App, string Action, string? Argument, bool WhileRecording, bool Disabled);

/// <param name="Id">The control of the model, or the label of a raw address.</param>
/// <param name="Zones">The apps that keep it.</param>
/// <param name="IsPage">The one the suite keeps to change page.</param>
public sealed record OverviewControl(string Id, string Label, (int Column, int Row)? Grid, IReadOnlyList<ControlUse> Uses,
    IReadOnlyList<string> Zones, bool IsPage)
{
    /// <summary>The apps with a live claim on it, in order: a map that is off does not count.</summary>
    public IReadOnlyList<string> LiveApps { get; } =
        Uses.Where(use => !use.Disabled).Select(use => use.App).Concat(Zones).Distinct().Order(StringComparer.Ordinal).ToList();
}

/// <param name="Person">`_`, or the id of the person's profile.</param>
/// <param name="Match">The port's name as the first map says it.</param>
/// <param name="Model">The model's name when the core knows it.</param>
/// <param name="Layout">Columns and rows of its face.</param>
public sealed record OverviewDevice(string Person, string Match, string? Model, (int Columns, int Rows)? Layout, string? PageControl,
    IReadOnlyList<string> Apps, IReadOnlyList<OverviewControl> Controls)
{
    public string Id => Person + "\0" + Match;
    public string Title => Model ?? Match;
    /// <summary>It can be drawn: it has a layout and some control on it.</summary>
    public bool HasFace => Layout is not null && Controls.Any(control => control.Grid is not null);
    public OverviewControl? Control(string? id) => Controls.FirstOrDefault(control => control.Id == id);
}

public sealed record OverviewPerson(string Id, IReadOnlyList<OverviewDevice> Devices);

public enum ConflictWinner { RecordingApp, FirstConnected, PageChange, FirstInMap, Skipped }

/// <param name="WinnerApp">The app that records, when it decides.</param>
public sealed record OverviewConflict(ControllerConflictKind Kind, string Person, string? Device, string? Control, string? ControlLabel,
    IReadOnlyList<string> Apps, ConflictWinner Winner, string? WinnerApp);

/// <summary>
/// What «Controladores» shows: the maps of every app by person's profile and device, and who wins where they clash
/// (`ControllerOverview` on Mac). Only read.
/// </summary>
/// <param name="MapCount">The maps found, readable or not.</param>
public sealed record ControllerOverview(IReadOnlyList<OverviewPerson> People, IReadOnlyList<OverviewConflict> Conflicts, int MapCount)
{
    public static readonly ControllerOverview Empty = new([], [], 0);

    public IEnumerable<OverviewDevice> Devices => People.SelectMany(person => person.Devices);

    public IEnumerable<OverviewConflict> ConflictsOf(OverviewDevice device) =>
        Conflicts.Where(conflict => conflict.Person == device.Person && conflict.Device is { } match && ControllerMaps.Overlap(match, device.Match));

    /// <param name="recording">The apps that record now, for who keeps a disputed control.</param>
    public static ControllerOverview Build(ControllerMaps maps, IReadOnlyList<MidiProfile> profiles, IReadOnlyList<string> recording)
    {
        var people = maps.Entries.Select(entry => entry.Profile).Distinct().Order(StringComparer.Ordinal)
            .Select(person => new OverviewPerson(person, DevicesOf(person, maps, profiles))).ToList();
        var conflicts = maps.Clashes(profiles).Select(clash =>
        {
            var winnerApp = clash.Kind == ControllerConflictKind.Zone ? recording.FirstOrDefault(app => clash.Apps.Contains(app)) : null;
            var winner = clash.Kind switch
            {
                ControllerConflictKind.Zone => winnerApp is null ? ConflictWinner.FirstConnected : ConflictWinner.RecordingApp,
                ControllerConflictKind.Reserved => ConflictWinner.PageChange,
                ControllerConflictKind.Repeated => ConflictWinner.FirstInMap,
                _ => ConflictWinner.Skipped,
            };
            var device = clash.Device is null ? null : people.First(person => person.Id == clash.Profile).Devices
                .FirstOrDefault(item => ControllerMaps.Overlap(clash.Device, item.Match));
            return new OverviewConflict(clash.Kind, clash.Profile, clash.Device, clash.Control,
                device?.Control(clash.Control)?.Label ?? clash.Control, clash.Apps, winner, winnerApp);
        }).ToList();
        return new ControllerOverview(people, conflicts, maps.Entries.Count);
    }

    static List<OverviewDevice> DevicesOf(string person, ControllerMaps maps, IReadOnlyList<MidiProfile> profiles)
    {
        var groups = new List<(string Match, List<(string App, bool Enabled, ControllerDeviceMap Map)> Pieces)>();
        foreach (var entry in maps.Entries.Where(entry => entry.Profile == person))
        {
            if (entry.File is not { } file) continue;
            foreach (var device in file.Devices)
            {
                var group = groups.FirstOrDefault(other => ControllerMaps.Overlap(other.Match, device.Match));
                if (group.Pieces is null) groups.Add(group = (device.Match, []));
                group.Pieces.Add((entry.App, file.Enabled, device));
            }
        }
        return groups.Select(group => Device(person, group.Match, group.Pieces, maps, profiles)).ToList();
    }

    static OverviewDevice Device(string person, string match, List<(string App, bool Enabled, ControllerDeviceMap Map)> pieces,
        ControllerMaps maps, IReadOnlyList<MidiProfile> profiles)
    {
        var model = pieces.Select(piece => MidiProfile.Find(profiles, piece.Map.Profile)).FirstOrDefault(found => found is not null);
        var page = pieces.Select(piece => maps.PageControl(piece.Map, profiles)).FirstOrDefault(found => found is not null);
        var controls = new Dictionary<string, (List<ControlUse> Uses, List<string> Zones)>();
        (List<ControlUse> Uses, List<string> Zones) Touch(string id)
        {
            if (!controls.TryGetValue(id, out var known)) controls[id] = known = (new List<ControlUse>(), new List<string>());
            return known;
        }
        string? IdOf(ControllerMapping mapping)
        {
            if (mapping.Control is { } control) return control;
            if (mapping.Key is not { } key) return null;
            return model?.Control(key) is { } same ? model.Primary(same).Id : key.Label;
        }
        foreach (var (app, enabled, map) in pieces)
        {
            foreach (var (mapping, whileRecording) in map.Mappings.Select(mapping => (mapping, false)).Concat(map.Recording.Select(mapping => (mapping, true))))
                if (IdOf(mapping) is { } id) Touch(id).Uses.Add(new ControlUse(app, mapping.Action, mapping.Argument, whileRecording, !enabled));
            foreach (var id in map.Zones)
                if (Touch(id).Zones is var zones && !zones.Contains(app)) zones.Add(app);
        }
        if (page is not null) Touch(page);
        var order = new Dictionary<string, int>();
        foreach (var control in model?.Controls ?? [])
        {
            order.TryAdd(control.Id, order.Count);
            // The whole face, so a free control is seen as free.
            if (control.Grid is not null && control.MirrorOf is null) Touch(control.Id);
        }
        var list = controls.OrderBy(pair => order.GetValueOrDefault(pair.Key, int.MaxValue)).ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new OverviewControl(pair.Key, model?.Control(pair.Key)?.Label ?? pair.Key, model?.Control(pair.Key)?.Grid,
                pair.Value.Uses, pair.Value.Zones, pair.Key == page)).ToList();
        return new OverviewDevice(person, match, model?.Name, model?.Layout, page, pieces.Select(piece => piece.App).Distinct().ToList(), list);
    }
}
