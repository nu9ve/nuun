using System.Globalization;
using System.Text.Json.Nodes;
using Nu9ve.Theme;
using Nuun.Core.Ingest;
using Nuun.Core.Localization;

namespace Nuun.Core.Library;

// Jornadas (docs/features/day-and-search.md §1): what was recorded in one outing, as the engine's `days` joins it, the pair of
// NuunCore/Days.swift. Values, words and the geometry of its timeline only; the window and the engine do the rest.

/// <summary>The project a block without one may be of. <paramref name="From"/>: `manifest`, or the source of the nearest thing with a project.</summary>
public sealed record DaySuggestion(string Name, string Country, string From, int Minutes);

/// <summary>What one source kept recording for one project, or one devyat session.</summary>
public sealed class DayBlock
{
    /// <summary>`camera`, `drone`, `360`, `audio`, `stalker`, `other` or `note`.</summary>
    public string Source { get; }
    /// <summary>`saved` (backed up: never assigned from here), `session`, `note` or `card`.</summary>
    public string State { get; }
    /// <summary>Seconds since the epoch; both are the same when nobody says how long it lasted.</summary>
    public double Start { get; }
    public double End { get; }
    public int Count { get; }
    public string Project { get; }
    public string Country { get; }
    /// <summary>Its time says no zone, so it was read as this PC's.</summary>
    public bool Floating { get; }
    /// <summary>Asks for a project.</summary>
    public bool Waiting { get; }
    public string Title { get; }
    public DaySuggestion? Suggestion { get; }

    // What it holds, one of the four.
    public IReadOnlyList<string> Assets { get; }
    /// <summary>`session_id`, `path` and `tag` of each session.</summary>
    public IReadOnlyList<JsonNode?> Sessions { get; }
    /// <summary>`app` and `id` of each note.</summary>
    public IReadOnlyList<JsonNode?> Notes { get; }
    /// <summary>The ids of the card's clips.</summary>
    public IReadOnlyList<string> Units { get; }

    public DayBlock(JsonNode? value)
    {
        Source = J.S(value, "source");
        State = J.S(value, "state");
        Start = J.D(value, "start");
        End = Math.Max(Start, J.D(value, "end"));
        Count = J.I(value, "count");
        Project = J.S(value, "project");
        Country = J.S(value, "country");
        Floating = J.B(value, "floating");
        Waiting = J.B(value, "waiting");
        Title = J.S(value, "title");
        Suggestion = J.S(value, "suggestion", "name") is { Length: > 0 } name
            ? new DaySuggestion(name, J.S(value, "suggestion", "country"), J.S(value, "suggestion", "from"), J.I(value, "suggestion", "minutes"))
            : null;
        Assets = J.Strings(value, "assets");
        Sessions = J.Arr(value, "sessions");
        Notes = J.Arr(value, "notes");
        Units = J.Strings(value, "units");
        // Its first thing: the block keeps its id when others join it or it gets a project.
        Id = State switch
        {
            "session" => "session/" + J.S(Sessions.FirstOrDefault(), "session_id"),
            "note" => "note/" + (Notes.Count == 0 ? "" : J.S(Notes[0], "app") + "/" + J.S(Notes[0], "id")),
            "card" => "card/" + (Units.FirstOrDefault() ?? ""),
            _ => "saved/" + (Assets.FirstOrDefault() ?? ""),
        };
    }

    public string Id { get; }

    public bool Assignable => State != "saved";
}

/// <summary>One outing: a stretch of recording without a long silence. It may go past midnight.</summary>
public sealed class DayOuting
{
    public string Id { get; }
    public double Start { get; }
    public double End { get; }
    public IReadOnlyList<string> Sources { get; }
    public IReadOnlyList<string> Projects { get; }
    /// <summary>Blocks that ask for a project.</summary>
    public int Waiting { get; }
    public IReadOnlyList<DayBlock> Blocks { get; }

    public DayOuting(JsonNode? value)
    {
        Id = J.S(value, "id");
        Start = J.D(value, "start");
        End = J.D(value, "end");
        Sources = J.Strings(value, "sources");
        Projects = J.Strings(value, "projects");
        Waiting = J.I(value, "waiting");
        Blocks = J.Arr(value, "blocks").Select(block => new DayBlock(block)).ToList();
    }

    /// <summary>The lanes in the engine's order, each with its blocks.</summary>
    public IReadOnlyList<(string Source, IReadOnlyList<DayBlock> Blocks)> Lanes =>
        Sources.Select(source => (source, (IReadOnlyList<DayBlock>)Blocks.Where(block => block.Source == source).ToList())).ToList();

    public bool HasCard => Blocks.Any(block => block.State == "card");
}

/// <summary>One answer of `days`.</summary>
public sealed class DaysAnswer
{
    public static DaysAnswer Empty { get; } = new(new List<DayOuting>());

    public IReadOnlyList<DayOuting> Outings { get; }
    /// <summary>Backed-up things whose camera did not say when.</summary>
    public int NoTime { get; }
    /// <summary>Clips of the card without a time, and those the backup already has.</summary>
    public int CardNoTime { get; }
    public int CardAlready { get; }

    public DaysAnswer(IReadOnlyList<DayOuting> outings) => Outings = outings;

    public DaysAnswer(JsonNode? value) : this(J.Arr(value, "outings").Select(outing => new DayOuting(outing)).ToList())
    {
        NoTime = J.I(value, "no_time");
        CardNoTime = J.I(value, "card", "no_time");
        CardAlready = J.I(value, "card", "already");
    }

    public IReadOnlyList<string> Projects =>
        Outings.SelectMany(outing => outing.Projects).Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The outings a list shows: only those that ask for something, only those of a project, or all.</summary>
    public IReadOnlyList<DayOuting> Shown(bool waiting, string project) =>
        Outings.Where(outing => (!waiting || outing.Waiting > 0) && (project.Length == 0 || outing.Projects.Contains(project))).ToList();

    /// <summary>
    /// The outing to keep in view after reading again: the same one, else the one that now holds what it held (a card may
    /// give it an earlier start, and with it another id), else the first of <paramref name="shown"/>.
    /// </summary>
    public static DayOuting? Following(DayOuting? previous, IReadOnlyList<DayOuting> shown)
    {
        if (previous is null) return shown.FirstOrDefault();
        if (shown.FirstOrDefault(outing => outing.Id == previous.Id) is { } same) return same;
        var held = previous.Blocks.Select(block => block.Id).ToHashSet();
        return shown.FirstOrDefault(outing => outing.Blocks.Any(block => held.Contains(block.Id))) ?? shown.FirstOrDefault();
    }
}

/// <summary>Where a block goes in its lane. Blocks that would cover each other go one under the other (<paramref name="Row"/>).</summary>
public sealed record DayPlace(string Id, double X, double Width, int Row);

/// <summary>The scale of an outing's timeline: whole steps that hold everything in it, and where each block goes.</summary>
public sealed class DayScale
{
    static readonly double[] Steps = [.. new double[] { 5, 10, 15, 30, 60, 120, 180, 360, 720 }.Select(minutes => minutes * 60)];
    const double MostTicks = 8;

    public double Start { get; }
    public double End { get; }
    public IReadOnlyList<double> Ticks { get; }

    /// <param name="offset">This PC's seconds from UTC, so a step falls on the clock's own hours.</param>
    public DayScale(DayOuting outing, double offset)
    {
        var from = outing.Blocks.Count == 0 ? outing.Start : outing.Blocks.Min(block => block.Start);
        var to = Math.Max(from, outing.Blocks.Count == 0 ? outing.End : outing.Blocks.Max(block => block.End));
        (double First, double Last) Bounds(double step)
        {
            var first = Math.Floor((from + offset) / step) * step - offset;
            var last = Math.Ceiling((to + offset) / step) * step - offset;
            return (first, Math.Max(last, first + step));
        }
        var chosen = Steps[^1];
        foreach (var step in Steps)
        {
            var (first, last) = Bounds(step);
            if ((last - first) / step > MostTicks) continue;
            chosen = step;
            break;
        }
        (Start, End) = Bounds(chosen);
        Ticks = Enumerable.Range(0, (int)Math.Round((End - Start) / chosen) + 1).Select(i => Start + i * chosen).ToList();
    }

    public double Fraction(double time) => Math.Clamp((time - Start) / (End - Start), 0, 1);

    /// <summary>Where a lane's blocks go in <paramref name="width"/>: to scale, but never too narrow to click nor out of the lane.</summary>
    public IReadOnlyList<DayPlace> Places(IEnumerable<DayBlock> blocks, double width, double smallest = 26, double gap = 2)
    {
        var ends = new List<double>();
        var places = new List<DayPlace>();
        foreach (var block in blocks.OrderBy(block => block.Start))
        {
            var from = Fraction(block.Start) * width;
            var size = Math.Min(Math.Max(Fraction(block.End) * width - from, smallest), Math.Max(width, smallest));
            var x = Math.Max(0, Math.Min(from, width - size));
            var row = ends.FindIndex(end => end + gap <= x);
            if (row < 0) { row = ends.Count; ends.Add(x + size); }
            else ends[row] = x + size;
            places.Add(new DayPlace(block.Id, x, size, row));
        }
        return places;
    }

    /// <summary>How many rows a lane needs.</summary>
    public static int Rows(IReadOnlyList<DayPlace> places) => places.Count == 0 ? 1 : places.Max(place => place.Row) + 1;
}

/// <summary>
/// The color of each project of an outing: a tile with its name on it, readable in every skin. The name is always written
/// too, so the color only helps.
/// </summary>
public static class DayInk
{
    public static readonly IReadOnlyList<string> Hues = ["#AF52DE", "#00A88F", "#FF9500", "#007AFF", "#FF2D55", "#34C759", "#5856D6"];
    const double Tint = 0.28;

    static ThemeColor Hue(int index) => ThemeColor.Hex(Hues[index % Hues.Count]);
    public static ThemeColor Tile(int index, ThemeRoles roles) => roles.Surface.Mixed(Hue(index), Tint);

    /// <summary>Text and outline: at least 4.5:1 on the tile and on the skin's surfaces.</summary>
    public static ThemeColor Text(int index, ThemeRoles roles) =>
        Hue(index).Readable([roles.Canvas, roles.Surface, roles.Raised, Tile(index, roles)]);
}

/// <summary>One assignment as it was before, for «Deshacer».</summary>
public sealed class DayAssignment(string project)
{
    /// <summary>The project given, as it was saved.</summary>
    public string Project { get; } = project;
    /// <summary>What `capture_tags_restore` takes: `session_id`, `tag` (before) and `expected` (what was saved).</summary>
    public List<JsonObject> Tags { get; } = [];
    public List<(JsonNode Target, JsonNode? Before)> Notes { get; } = [];
    public List<(string Id, string Project)> Units { get; } = [];
    public bool IsEmpty => Tags.Count == 0 && Notes.Count == 0 && Units.Count == 0;

    /// <summary>Remembers the sessions just tagged with <paramref name="saved"/>, the answer of `save_capture_tags`.</summary>
    public void Remember(IEnumerable<JsonNode?> sessions, JsonNode? saved)
    {
        foreach (var session in sessions)
            Tags.Add(new JsonObject { ["session_id"] = J.S(session, "session_id"), ["tag"] = J.Copy(J.At(session, "tag")), ["expected"] = J.Copy(saved) });
    }

    public JsonObject RestoreTags() => new() { ["tags"] = new JsonArray([.. Tags.Select(J.Copy)]) };

    /// <summary>The clips to give back, by the project they had: only those that still have what was given here.</summary>
    public IReadOnlyList<(string Project, IReadOnlySet<string> Ids)> RestoreUnits(IReadOnlyList<IngestUnit> now)
    {
        var kept = now.Where(unit => unit.Project == Project).Select(unit => unit.Id).ToHashSet();
        return Units.Where(unit => kept.Contains(unit.Id)).GroupBy(unit => unit.Project)
            .Select(group => (group.Key, (IReadOnlySet<string>)group.Select(unit => unit.Id).ToHashSet())).ToList();
    }
}

/// <summary>What the view asks the engine and how a person reads an outing and its blocks.</summary>
public static class DaysText
{
    /// <summary>The clips of the source Ingreso has read, as `days` takes them; null while there is none.</summary>
    public static JsonArray? Card(IngestDraft draft, string? archive)
    {
        if (draft.SourceKind != "card" || !draft.ContentLoaded(archive)) return null;
        var clips = new JsonArray();
        foreach (var unit in draft.Units.Where(unit => !unit.IsSupport && !unit.Discard))
            clips.Add((JsonNode)new JsonObject
            {
                ["id"] = unit.Id, ["created_at"] = unit.CreatedAt, ["path"] = unit.PreviewPath ?? unit.Paths.FirstOrDefault() ?? "",
                ["camera"] = unit.Camera == "auto" ? unit.DetectedFamily : unit.Camera, ["kind"] = unit.Category,
                ["project"] = unit.Project.Length == 0 ? draft.Project : unit.Project,
            });
        return clips.Count == 0 ? null : clips;
    }

    /// <summary>A few of what is backed up in the blocks in view, spread along them: `day_previews` opens few files.</summary>
    public static IReadOnlyList<string> Samples(IEnumerable<DayBlock> blocks, int most = 8)
    {
        var all = blocks.SelectMany(block => block.Assets).ToList();
        return all.Count <= most ? all : Enumerable.Range(0, most).Select(i => all[i * (all.Count - 1) / (most - 1)]).ToList();
    }

    /// <summary>One suggestion for everything picked, or none: two different ones are the person's to split.</summary>
    public static DaySuggestion? Suggestion(IReadOnlyList<DayBlock> assignable)
    {
        if (assignable.Count == 0 || assignable[0].Suggestion is not { } first) return null;
        return assignable.All(block => block.Suggestion?.Name == first.Name) ? first : null;
    }

    public static string Source(string key) => key switch
    {
        "camera" => Loc.T("Cámara"),
        "drone" => Loc.T("Dron"),
        "360" => "360°",
        "audio" => Loc.T("Audio"),
        "stalker" => "devyat",
        "note" => Loc.T("Notas"),
        _ => Loc.T("Otros"),
    };

    static DateTimeOffset Local(double time) => DateTimeOffset.FromUnixTimeSeconds((long)Math.Floor(time)).ToLocalTime();

    /// <summary>Seconds from UTC of this PC at <paramref name="time"/>, for <see cref="DayScale"/>.</summary>
    public static double Offset(double time) => Local(time).Offset.TotalSeconds;

    /// <summary>«sáb 19 dic 2026».</summary>
    public static string Day(double time) => Local(time).ToString(Loc.English ? "ddd, MMM d, yyyy" : "ddd d MMM yyyy", Timestamps.DateCulture);
    /// <summary>«sábado, 19 de diciembre de 2026».</summary>
    public static string LongDay(double time) => Local(time).ToString(Loc.English ? "dddd, MMMM d, yyyy" : "dddd, d 'de' MMMM 'de' yyyy", Timestamps.DateCulture);
    public static string Hour(double time) => Local(time).ToString("HH:mm", CultureInfo.InvariantCulture);
    public static string Hours(double from, double to) => to - from < 60 ? Hour(from) : Hour(from) + " – " + Hour(to);

    /// <summary>«50 min», not «50:00»: next to the hours of the timeline that reads as one.</summary>
    public static string Length(double seconds)
    {
        var total = (long)Math.Round(Math.Max(0, seconds));
        if (total < 60) return Loc.F("{0} s", total);
        if (total < 600) return total % 60 == 0 ? Loc.F("{0} min", total / 60) : Loc.F("{0} min", total / 60) + " " + Loc.F("{0} s", total % 60);
        var minutes = (long)Math.Round(total / 60.0);
        if (minutes < 60) return Loc.F("{0} min", minutes);
        return minutes % 60 == 0 ? Loc.F("{0} h", minutes / 60) : Loc.F("{0} h", minutes / 60) + " " + Loc.F("{0} min", minutes % 60);
    }

    public static string Count(DayBlock block) => block.Source switch
    {
        "stalker" => block.End - block.Start < 1 ? Loc.T("Sesión") : Length(block.End - block.Start),
        "note" => Loc.Count(block.Count, "{0} nota", "{0} notas"),
        _ => Loc.Count(block.Count, "{0} toma", "{0} tomas"),
    };

    public static string State(DayBlock block) => block.State switch
    {
        "session" => Loc.T("sin respaldar"),
        "card" => Loc.T("en la tarjeta, sin respaldar"),
        "note" => block.Project.Length == 0 && !block.Waiting ? Loc.T("revisada sin proyecto") : "",
        _ => Loc.T("respaldado"),
    };

    public static string Project(DayBlock block) => block.Project.Length == 0 ? Loc.T("Sin proyecto") : block.Project;

    /// <summary>Why a project is suggested.</summary>
    public static string Why(DaySuggestion near)
    {
        if (near.From == "manifest") return Loc.T("Lo sugiere el manifiesto de la sesión");
        var what = near.From == "stalker" ? Loc.T("una sesión de devyat") : Loc.T("otro material");
        if (near.Minutes == 0) return Loc.F("Se grabó junto con {0} de ese proyecto", what);
        var away = near.Minutes < 60 ? Loc.F("{0} min", near.Minutes) : Loc.F("{0} h", near.Minutes / 60);
        return Loc.F("A {0} de {1} de ese proyecto", away, what);
    }

    /// <summary>The engine's reasons, in the words of this page.</summary>
    public static string? Explain(string code) => code switch
    {
        "tag_changed" => Loc.T("Esa sesión cambió de proyecto después; se queda como está."),
        "unknown_method" or "not_ported" => Loc.T("El motor de esta instalación todavía no junta lo grabado por salidas. Actualiza nüün para ver Jornadas."),
        _ => null,
    };
}
