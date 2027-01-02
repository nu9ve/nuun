using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Nuun.Core.Localization;

namespace Nuun.Core.Library;

// Lo dicho (docs/features/day-and-search.md §2): what `speech_search` and `speech_lines` answer, the pair of NuunCore/Speech.swift.
// Values and words only; the engine finds and the window shows.

/// <summary>A piece of a line, and whether it is what was looked for.</summary>
public sealed record SpeechPart(string Text, bool Match);

/// <summary>One place where it was said.</summary>
public sealed class SpeechHit
{
    /// <summary>Its place among the lines of the video or the note.</summary>
    public int Line { get; }
    /// <summary>Seconds into the video; null in a note.</summary>
    public double? Start { get; }
    public IReadOnlyList<SpeechPart> Parts { get; }
    public string Text { get; }

    public SpeechHit(JsonNode? value)
    {
        Line = J.I(value, "line");
        Start = J.IsNull(value, "start") ? null : J.D(value, "start");
        Parts = J.Arr(value, "parts").Select(part =>
        {
            var pair = J.Arr(part);
            return new SpeechPart(pair.Count > 0 ? J.S(pair[0]) : "", pair.Count > 1 && J.B(pair[1]));
        }).ToList();
        Text = string.Concat(Parts.Select(part => part.Text));
    }
}

/// <summary>A video or a note with what was found in it.</summary>
public sealed class SpeechGroup
{
    public bool IsNote { get; }
    /// <summary>The video in the index; it changes when its transcript does, so it is not the identity.</summary>
    public int Clip { get; }
    public string AssetId { get; }
    public string App { get; }
    public string NoteId { get; }
    public string Name { get; }
    public string Project { get; }
    public bool Voice { get; }
    /// <summary>When it was recorded or written, in seconds since the epoch.</summary>
    public double? At { get; }
    public IReadOnlyList<SpeechHit> Hits { get; }
    /// <summary>All the matches; <see cref="Hits"/> brings the first ones.</summary>
    public int Count { get; }
    /// <summary>A note's lines, numbered as its hits are: the engine leaves the empty ones out.</summary>
    public IReadOnlyList<string> NoteLines { get; }

    public SpeechGroup(JsonNode? value)
    {
        IsNote = J.S(value, "kind") == "note";
        Clip = J.I(value, "clip");
        AssetId = J.S(value, "asset_id");
        App = J.S(value, "app");
        NoteId = J.S(value, "id");
        Name = J.S(value, "name");
        Project = J.S(value, "project");
        Voice = J.B(value, "voice");
        At = J.IsNull(value, "at") ? null : J.D(value, "at");
        Hits = J.Arr(value, "hits").Select(hit => new SpeechHit(hit)).ToList();
        Count = J.I(value, "count");
        NoteLines = J.S(value, "text").Split('\n').Select(Clean).Where(line => line.Length > 0).ToList();
        Id = IsNote ? $"note/{App}/{NoteId}" : $"video/{AssetId}/{Name}";
    }

    public string Id { get; }

    /// <summary>Its first match, where it opens.</summary>
    public int? FirstLine => Hits.Count == 0 ? null : Hits[0].Line;

    /// <summary>One space between words, as the engine keeps them.</summary>
    static string Clean(string line)
    {
        var words = new StringBuilder(line.Length);
        var gap = false;
        foreach (var c in line)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { gap = words.Length > 0; continue; }
            if (gap) words.Append(' ');
            gap = false;
            words.Append(c);
        }
        return words.ToString();
    }
}

/// <summary>One answer of `speech_search`.</summary>
public sealed class SpeechAnswer
{
    public static SpeechAnswer Empty { get; } = new(null);

    /// <summary>There was enough to look for: with a single letter nothing is searched.</summary>
    public bool Searched { get; }
    public IReadOnlyList<SpeechGroup> Groups { get; }
    /// <summary>Videos and notes found; <see cref="Groups"/> brings the first ones.</summary>
    public int Found { get; }
    public IReadOnlyList<string> Projects { get; }
    // How much there is to search.
    public int Videos { get; }
    public int Notes { get; }
    public double Seconds { get; }
    /// <summary>The index was made at least once.</summary>
    public bool Indexed { get; }
    /// <summary>How Clipper answered the last time: `ok`, `none` (not asked), `unavailable` or `failed`.</summary>
    public string Clipper { get; }
    /// <summary>Videos whose transcript is only in Clipper's cache; null when it does not say.</summary>
    public int? Unsaved { get; }

    public SpeechAnswer(JsonNode? value)
    {
        Searched = J.B(value, "searched");
        Groups = J.Arr(value, "groups").Select(group => new SpeechGroup(group)).ToList();
        Found = J.I(value, "found");
        Projects = J.Strings(value, "projects").Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        Videos = J.I(value, "videos");
        Notes = J.I(value, "notes");
        Seconds = J.D(value, "seconds");
        Indexed = J.S(value, "indexed_at").Length > 0;
        Clipper = J.S(value, "clipper");
        Unsaved = value?["unsaved"] is null ? null : J.I(value, "unsaved");
    }
}

public enum SpeechKind { All, Video, Note }

/// <summary>How far back, in days.</summary>
public enum SpeechSpan { Always = 0, Month = 30, Quarter = 90, Year = 365 }

/// <summary>What the person asks for.</summary>
public sealed record SpeechFilter(string Query = "", SpeechKind Kind = SpeechKind.All, string Project = "", SpeechSpan Span = SpeechSpan.Always)
{
    public bool Narrowed => Kind != SpeechKind.All || Project.Length > 0 || Span != SpeechSpan.Always;

    /// <summary>The same words, everywhere.</summary>
    public SpeechFilter Wide => new(Query);

    /// <param name="now">Seconds since the epoch.</param>
    public JsonObject Parameters(double now)
    {
        var parameters = new JsonObject { ["q"] = Query.Trim() };
        if (Kind != SpeechKind.All) parameters["kind"] = Kind == SpeechKind.Video ? "video" : "note";
        if (Project.Length > 0) parameters["project"] = Project;
        if (Span != SpeechSpan.Always) parameters["from"] = now - (int)Span * 86_400.0;
        return parameters;
    }
}

public sealed record SpeechLine(int Id, string Text, double Start, double End);

/// <summary>Everything said in one video (`speech_lines`), and where it is.</summary>
public sealed class SpeechClip
{
    public IReadOnlyList<SpeechLine> Lines { get; }
    /// <summary>The video on a connected disk; empty when there is none.</summary>
    public string Path { get; }
    /// <summary>The disks that hold it.</summary>
    public IReadOnlyList<string> Volumes { get; }

    public SpeechClip(JsonNode? value)
    {
        Lines = J.Arr(value, "lines").Select(line => new SpeechLine(J.I(line, "line"), J.S(line, "text"), J.D(line, "start"), J.D(line, "end"))).ToList();
        // The engine joins the disk's root and the catalog's «/»: Windows opens it with its own separator.
        Path = J.S(value, "path").Replace('/', '\\');
        Volumes = J.Strings(value, "volumes").Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>The line being said at <paramref name="time"/>: the last one that began. Null before the first.</summary>
    public int? LineAt(double time)
    {
        // A player that jumped to a line may land a hair before it.
        int low = 0, high = Lines.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Lines[middle].Start <= time + 0.05) low = middle + 1; else high = middle;
        }
        return low == 0 ? null : Lines[low - 1].Id;
    }

    /// <summary>When a line begins; null when there is no such line.</summary>
    public double? StartOf(int line) => Lines.FirstOrDefault(one => one.Id == line)?.Start;
}

/// <summary>
/// What was typed, read as the engine reads it (`query` in speech.rs): accents and capitals do not matter, a word of three
/// letters or more finds those that begin the same, and quotes ask for the exact phrase. The engine marks what it found;
/// this marks the whole transcript, where a match may be said across two lines.
/// </summary>
public sealed class SpeechQuery
{
    readonly record struct Token(string Text, int From, int To);
    sealed record Term(IReadOnlyList<string> Words, bool Prefix);

    readonly List<Term> terms = [];

    /// <summary>What was typed.</summary>
    public string Typed { get; }

    public SpeechQuery(string typed)
    {
        Typed = typed;
        var pieces = typed.Replace('“', '"').Replace('”', '"').Replace('«', '"').Replace('»', '"').Split('"');
        for (var i = 0; i < pieces.Length; i++)
        {
            if (i % 2 == 1) { Add(pieces[i], prefix: false); continue; }
            foreach (var word in pieces[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                Add(word, prefix: word.EnumerateRunes().Count() >= 3);
        }
        // A single letter is not enough to look for.
        if (terms.Sum(term => term.Words.Sum(word => word.Length)) < 2) terms.Clear();
    }

    void Add(string text, bool prefix)
    {
        var words = Tokens(text).Select(token => token.Text).ToList();
        if (words.Count > 0) terms.Add(new Term(words, prefix));
    }

    /// <summary>Everything asked for is in <paramref name="text"/>.</summary>
    public bool Finds(string text)
    {
        if (terms.Count == 0) return false;
        var tokens = Tokens(text);
        return terms.All(term => Places(term, tokens).Any());
    }

    /// <summary><paramref name="text"/> in pieces, with each thing asked for marked: all of them or only some.</summary>
    public IReadOnlyList<SpeechPart> Mark(string text)
    {
        var tokens = terms.Count == 0 ? [] : Tokens(text);
        var parts = new List<SpeechPart>();
        var written = 0;
        void Write(int to, bool match)
        {
            if (to <= written) return;
            if (match && parts.Count > 0 && parts[^1].Match) parts[^1] = new SpeechPart(parts[^1].Text + text[written..to], true);
            else parts.Add(new SpeechPart(text[written..to], match));
            written = to;
        }
        foreach (var (from, to) in terms.SelectMany(term => Places(term, tokens)).OrderBy(place => place.From).ThenBy(place => place.To))
        {
            Write(from, false);
            Write(to, true);
        }
        Write(text.Length, false);
        return parts;
    }

    static IEnumerable<(int From, int To)> Places(Term term, List<Token> tokens)
    {
        var last = term.Words.Count - 1;
        for (var i = 0; i + last < tokens.Count; i++)
        {
            var same = true;
            for (var j = 0; same && j <= last; j++)
                same = j == last && term.Prefix ? tokens[i + j].Text.StartsWith(term.Words[j], StringComparison.Ordinal) : tokens[i + j].Text == term.Words[j];
            if (same) yield return (tokens[i].From, tokens[i + last].To);
        }
    }

    /// <summary>The words of a text without accents nor capitals, each with its place in it (FTS5's `unicode61 remove_diacritics 2`).</summary>
    static List<Token> Tokens(string text)
    {
        var tokens = new List<Token>();
        var word = new StringBuilder();
        int from = 0, at = 0;
        void End(int to)
        {
            if (word.Length > 0) tokens.Add(new Token(word.ToString(), from, to));
            word.Clear();
        }
        foreach (var rune in text.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (IsWord(category))
            {
                if (word.Length == 0) from = at;
                foreach (var c in rune.ToString().Normalize(NormalizationForm.FormD))
                    if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) word.Append(char.ToLowerInvariant(c));
            }
            // An accent written apart belongs to its letter.
            else if (category != UnicodeCategory.NonSpacingMark || word.Length == 0) End(at);
            at += rune.Utf16SequenceLength;
        }
        End(text.Length);
        return tokens;
    }

    static bool IsWord(UnicodeCategory category) => category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
        or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber
        or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber or UnicodeCategory.PrivateUse;
}

/// <summary>What the page shows in place of the results, or the results.</summary>
public enum SpeechShows { NoEngine, Loading, Unsupported, Failed, Nothing, Ask, NotFound, Results }

/// <summary>How a person reads the search and what it found.</summary>
public static class SpeechText
{
    /// <summary>«4:07» or «1:04:07», as a player shows it.</summary>
    public static string Clock(double seconds)
    {
        var whole = double.IsFinite(seconds) ? (long)Math.Clamp(seconds, 0, 1e9) : 0;
        return whole >= 3600 ? $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}" : $"{whole / 60}:{whole % 60:00}";
    }

    public static SpeechShows Shows(SpeechAnswer answer, bool live, bool loaded, bool failed, bool unsupported) =>
        !live ? SpeechShows.NoEngine
        : !loaded ? unsupported ? SpeechShows.Unsupported : failed ? SpeechShows.Failed : SpeechShows.Loading
        : answer.Videos + answer.Notes == 0 ? SpeechShows.Nothing
        : !answer.Searched ? SpeechShows.Ask
        : answer.Groups.Count == 0 ? SpeechShows.NotFound : SpeechShows.Results;

    /// <summary>There is nothing to search in yet, and why.</summary>
    public static string Nothing(SpeechAnswer answer, bool indexing) =>
        indexing ? Loc.T("Leyendo tus transcripciones…")
        : answer.Clipper == "unavailable" ? Loc.T("Los videos los transcribe Clipper, que no está en este PC. Tus notas se podrán buscar aquí en cuanto tengas alguna.")
        : Loc.T("Aquí se busca en los videos respaldados que Clipper ya transcribió, y en tus notas.");

    /// <summary>Nothing was found: because of the filters, because there is none of that kind, or because nobody said it.</summary>
    public static string NotFound(SpeechAnswer answer, SpeechFilter filter) =>
        filter.Kind == SpeechKind.Video && answer.Videos == 0 ? Loc.T("Todavía no hay videos transcritos en los que buscar.")
        : filter.Kind == SpeechKind.Note && answer.Notes == 0 ? Loc.T("Todavía no hay notas en las que buscar.")
        : filter.Narrowed ? Loc.T("Nadie lo dijo con estos filtros.")
        : Loc.T("No está en lo transcrito. Prueba con menos palabras.");

    /// <summary>How much can be searched, so that finding nothing can be understood.</summary>
    public static string Reach(SpeechAnswer answer)
    {
        var videos = Loc.Count(answer.Videos, "{0} video", "{0} videos");
        if (answer.Seconds >= 60) videos += " (" + DaysText.Length(answer.Seconds) + ")";
        return Loc.F("Se puede buscar en {0} y {1}.", videos, Loc.Count(answer.Notes, "{0} nota", "{0} notas"));
    }

    /// <summary>What Clipper leaves out of the search; null when nothing.</summary>
    public static string? Clipper(SpeechAnswer answer) => answer.Clipper switch
    {
        "failed" => Loc.T("Clipper no pudo dar su lista de transcripciones; actualízalo para sumar lo nuevo."),
        "unavailable" when answer.Videos == 0 => Loc.T("En este PC no está Clipper, que transcribe los videos: por ahora se busca en tus notas."),
        "unavailable" => Loc.T("En este PC no está Clipper: de lo nuevo sólo se suma lo que ya esté transcrito en el respaldo."),
        _ => null,
    };

    /// <summary>
    /// The transcripts without a backup, which the Mac's `SpeechBackupSheet` copies to MEDIA with Clipper's files: this
    /// client has no such sheet, and says so. Null when there is nothing to say.
    /// </summary>
    public static string? Backup(SpeechAnswer answer) => answer switch
    {
        { Clipper: "unavailable" } => Loc.T("Respaldar transcripciones pide Clipper: en nüün para Windows todavía no se puede."),
        { Unsaved: > 0 and var videos } => Loc.Count(videos,
            "La transcripción de {0} video está sólo en la caché de Clipper: nüün para Windows todavía no la respalda.",
            "Las transcripciones de {0} videos están sólo en la caché de Clipper: nüün para Windows todavía no las respalda."),
        _ => null,
    };

    public static string Title(SpeechGroup group) =>
        group.Name.Length > 0 ? group.Name : group.NoteLines.Count > 0 ? group.NoteLines[0] : Loc.T("Nota");

    /// <summary>«sáb 19 dic 2026 · mercado».</summary>
    public static string About(SpeechGroup group)
    {
        var project = group.Project.Length == 0 ? Loc.T("Sin proyecto") : group.Project;
        return group.At is { } at ? DaysText.Day(at) + " · " + project : project;
    }

    /// <summary>Which disk to connect; or that no registered disk has the video anymore.</summary>
    public static string Missing(SpeechClip clip) =>
        clip.Volumes.Count == 0 ? Loc.T("El video ya no está en ningún disco registrado.") : Loc.F("Conecta {0} para ver el video.", Either(clip.Volumes));

    /// <summary>«A», «A o B», «A, B o C».</summary>
    public static string Either(IReadOnlyList<string> names) =>
        names.Count < 2 ? names.FirstOrDefault() ?? "" : Loc.F("{0} o {1}", string.Join(", ", names.Take(names.Count - 1)), names[^1]);

    /// <summary>
    /// The same pieces, beginning a little before the first match: a transcript without times is one long line, and its
    /// match would not be in the two a result shows.
    /// </summary>
    public static IReadOnlyList<SpeechPart> Near(IReadOnlyList<SpeechPart> parts, int before = 40)
    {
        if (parts.Count < 2 || parts[0].Match || parts[0].Text.Length <= before * 3 / 2) return parts;
        var text = parts[0].Text;
        var from = text.Length - before;
        // From a whole word, unless the last one is longer than all that.
        var space = text.IndexOf(' ', from);
        if (space >= 0 && space < text.Length - 1) from = space + 1;
        else if (char.IsLowSurrogate(text[from])) from++;
        return [new SpeechPart("…" + text[from..], false), .. parts.Skip(1)];
    }

    public static bool IsUnsupported(string code) => code is "unknown_method" or "not_ported";

    /// <summary>The engine's reasons, in the words of this page.</summary>
    public static string? Explain(string code) => code switch
    {
        "unknown_method" or "not_ported" => Loc.T("El motor de esta instalación todavía no busca en lo dicho. Actualiza nüün para usarlo."),
        "unknown_clip" => Loc.T("Ese video ya no está en lo leído; busca de nuevo."),
        _ => null,
    };
}
