using System.Text.Json.Nodes;
using Nuun.Core.Localization;

namespace Nuun.Core.Library;

/// <summary>
/// One element of the Bandeja (nu9ve-items-v1) as the engine's `items_inbox` joins them: every app's folder with
/// the annotations applied. A port of NuunCore/Tray.swift; values only.
/// </summary>
public sealed record TrayItem
{
    /// <summary>`(app, id)` is the key (§5): two apps may share an id.</summary>
    public string Id => $"{App}/{ItemId}";
    public string App { get; init; } = "";
    public string ItemId { get; init; } = "";
    public string Kind { get; init; } = "";
    /// <summary>nüün wrote it: only these can be edited or deleted here; anyone's can be annotated.</summary>
    public bool Own { get; init; }
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public bool Done { get; init; }
    public bool Pinned { get; init; }
    public string Project { get; init; } = "";
    public string ProfileId { get; init; } = "";
    public string CreatedAt { get; init; } = "";
    public string UpdatedAt { get; init; } = "";
    public string Trigger { get; init; } = "";
    public string Command { get; init; } = "";
    /// <summary>A `link`'s own URL; <see cref="Urls"/> adds those of `links` and of the text.</summary>
    public string Url { get; init; } = "";
    public IReadOnlyList<string> Urls { get; init; } = [];
    public bool Favorite { get; init; }
    public string BrowserProfile { get; init; } = "";
    /// <summary>A note said to the microphone, with its audio file and how it was transcribed.</summary>
    public bool Voice { get; init; }
    public double Duration { get; init; }
    public string AudioPath { get; init; } = "";
    public string TranscriptModel { get; init; } = "";
    public bool? TranscriptFinal { get; init; }
    public IReadOnlyList<string> AnnotatedBy { get; init; } = [];
    public bool Remote { get; init; }
    public string RemoteName { get; init; } = "";
    /// <summary>When the phone captured it (`body.captured_at`); <see cref="CreatedAt"/> is when it arrived.</summary>
    public string CapturedAt { get; init; } = "";
    /// <summary>What the person decided of a note: `pending`, `kept`, `discarded`, `earlier`, or empty for what asks for nothing.</summary>
    public string Review { get; init; } = "";

    /// <summary>Every tag but the ones that keep a review's decision (the Mac's «Revisar notas»).</summary>
    public IReadOnlyList<string> OwnTags => [.. Tags.Where(tag => !Tray.ReviewTags.Contains(tag))];

    /// <summary>A phone wrote it (the `source:mobile` tag, Navi's convention).</summary>
    public bool Mobile => Tags.Contains(Tray.MobileTag);
    public string ShownAt => CapturedAt.Length == 0 ? CreatedAt : CapturedAt;

    public static TrayItem From(JsonNode? value) => new()
    {
        App = J.S(value, "app"),
        ItemId = J.S(value, "id"),
        Kind = J.S(value, "kind"),
        Own = J.B(value, "own"),
        Title = J.S(value, "title"),
        Text = J.S(value, "text"),
        Tags = J.Strings(value, "tags"),
        Done = J.B(value, "done"),
        Pinned = J.B(value, "pinned"),
        Project = J.S(value, "project"),
        ProfileId = J.S(value, "profile_id"),
        CreatedAt = J.S(value, "created_at"),
        UpdatedAt = J.S(value, "updated_at"),
        Trigger = J.S(value, "source", "trigger"),
        Command = J.S(value, "source", "command"),
        Url = J.S(value, "url"),
        Urls = J.Strings(value, "urls"),
        Favorite = J.B(value, "favorite"),
        BrowserProfile = J.S(value, "browser_profile"),
        Voice = J.B(value, "voice"),
        Duration = J.D(value, "duration_s"),
        AudioPath = J.S(value, "audio", "path"),
        TranscriptModel = J.S(value, "transcript", "model"),
        TranscriptFinal = J.OptionalBool(value, "transcript", "final"),
        AnnotatedBy = J.Arr(value, "annotated_by").Select(entry => J.S(entry, "app")).ToList(),
        CapturedAt = J.S(value, "body", "captured_at"),
        Review = J.S(value, "review"),
        Remote = J.S(value, "remote", "device_id").Length > 0,
        RemoteName = J.S(value, "remote", "name"),
    };

    /// <summary>What a row shows: its title, else the first line of its text, else its URL.</summary>
    public string Label
    {
        get
        {
            if (Title.Length > 0) return Title;
            var line = Text.Split('\n', '\r').Select(part => part.Trim()).FirstOrDefault(part => part.Length > 0) ?? "";
            if (line.Length > 0) return line.Length > 120 ? line[..119] + "…" : line;
            return Url.Length > 0 ? Url : Urls.FirstOrDefault() ?? ItemId;
        }
    }

    /// <summary>A voice note whose words have not arrived (or never will): it shows by its audio.</summary>
    public bool UntranscribedVoice =>
        Voice && Title.Length == 0 && string.IsNullOrWhiteSpace(Text) && Url.Length == 0 && Urls.Count == 0;

    /// <summary>The URL «Abrir» opens: the link's own, else the first one found.</summary>
    public string? OpenTarget => Url.Length > 0 ? Url : Urls.FirstOrDefault();
}

/// <summary>A URL inside a note or an idea, with the element it comes from.</summary>
public sealed record TrayNoteLink(string Url, string Saved, string FromApp, string FromId, string FromKind, string FromTitle,
    string Excerpt, string CreatedAt, string Trigger)
{
    public static TrayNoteLink From(JsonNode? value) => new(
        J.S(value, "url"), J.S(value, "saved"), J.S(value, "from", "app"), J.S(value, "from", "id"), J.S(value, "from", "kind"),
        J.S(value, "from", "title"), J.S(value, "from", "excerpt"), J.S(value, "from", "created_at"), J.S(value, "from", "source", "trigger"));
}

/// <summary>One answer of `items_inbox`.</summary>
public sealed record TrayPageData(IReadOnlyList<TrayItem> Items, IReadOnlyList<TrayNoteLink> NoteLinks,
    IReadOnlyDictionary<string, int> Kinds, IReadOnlyList<string> Profiles, IReadOnlyList<string> Projects,
    IReadOnlyList<string> Apps, string Migration)
{
    public static readonly TrayPageData Empty = new([], [], new Dictionary<string, int>(), [], [], [], "");

    /// <summary>Notes that wait for a decision, before the filters, and since when they count (empty until the review starts).</summary>
    public int ToReview { get; init; }
    public string ReviewSince { get; init; } = "";

    public static TrayPageData From(JsonNode? value) => new(
        J.Arr(value, "items").Select(TrayItem.From).ToList(),
        J.Arr(value, "note_links").Select(TrayNoteLink.From).ToList(),
        J.Obj(value, "facets", "kinds").ToDictionary(pair => pair.Key, pair => J.I(pair.Value)),
        J.Strings(value, "facets", "profiles"),
        J.Strings(value, "facets", "projects"),
        J.Strings(value, "facets", "apps"),
        J.S(value, "migration", "state"))
    {
        ToReview = J.I(value, "facets", "review", "pending"),
        ReviewSince = J.S(value, "facets", "review", "since"),
    };
}

/// <summary>
/// What the Bandeja asks for. Null is «any»; an empty profile or project is «without one». <paramref name="App"/> is applied
/// here (<see cref="Tray.Arranged"/>): `items_inbox` has no such filter.
/// </summary>
public sealed record TrayFilter(string? Kind = null, string? Profile = null, string? Project = null, string Query = "", bool ShowDone = true,
    bool ToReview = false, string? App = null)
{
    /// <summary>The parameters of `items_inbox`.</summary>
    public JsonObject Parameters()
    {
        var parameters = new JsonObject();
        if (!string.IsNullOrEmpty(Kind)) parameters["kind"] = Kind;
        if (Profile is not null) parameters["profile"] = Profile;
        if (Project is not null) parameters["project"] = Project;
        if (Query.Trim() is { Length: > 0 } query) parameters["q"] = query;
        if (!ShowDone) parameters["done"] = false;
        // Only the notes that wait for a decision (the review).
        if (ToReview) parameters["review"] = "pending";
        return parameters;
    }

    public string ProfileLabel => Profile switch { null => Loc.T("Perfil"), "" => Loc.T("Sin perfil"), { } p => p };
    public string ProjectLabel => Project switch { null => Loc.T("Proyecto"), "" => Loc.T("Sin proyecto"), { } p => p };
}

/// <summary>What Inicio says of the notes that wait (`NotesReview` in TrayReviewView.swift): how many, from where, and since when they count.</summary>
public sealed record NotesReview(int Count, IReadOnlyList<(string Name, int Count)> Sources, string Since)
{
    public static readonly NotesReview Empty = new(0, [], "");

    /// <summary>From a page read with `ToReview`: its rows are exactly the ones that wait.</summary>
    public static NotesReview From(TrayPageData page) => new(page.ToReview,
        page.Items.GroupBy(Tray.Source).Select(group => (Name: group.Key, Count: group.Count()))
            .OrderByDescending(source => source.Count).ThenBy(source => source.Name, StringComparer.Ordinal).ToList(), page.ReviewSince);

    public string Title => Loc.Count(Count, "1 nota por revisar", "{0} notas por revisar");
    /// <summary>«Navi 3 · devyat 1».</summary>
    public string Detail => string.Join(" · ", Sources.Select(source => $"{source.Name} {source.Count}"));

    public bool Equals(NotesReview? other) =>
        other is not null && Count == other.Count && Since == other.Since && Sources.SequenceEqual(other.Sources);
    public override int GetHashCode() => HashCode.Combine(Count, Since);
}

/// <summary>What the quick entry of Notas rápidas saves.</summary>
public abstract record QuickEntry
{
    /// <summary>Several web URLs and nothing else (a pasted list): one link each.</summary>
    public sealed record Links(IReadOnlyList<string> Urls) : QuickEntry;
    /// <summary>Any other text: one `items_save`, where the engine keeps a lone URL as a link and the rest as a note.</summary>
    public sealed record Text(string Value) : QuickEntry;
}

public static class Tray
{
    /// <summary>The kinds the Bandeja filters by, in the picker's order.</summary>
    public static readonly string[] Kinds = ["note", "link", "idea", "sound"];
    public const string MobileTag = "source:mobile";

    /// <summary>
    /// How a list of elements is ordered (`Tray.Order` on Mac): `recent`, when it was written or said; `edited`, the last
    /// time it changed; `source`, by app and then by `recent`; `name`. What is pinned always leads.
    /// </summary>
    public static readonly string[] OrderKeys = ["recent", "edited", "source", "name"];

    public static string OrderTitle(string order) => order switch
    {
        "edited" => Loc.T("Últimos cambios"),
        "source" => Loc.T("Por app"),
        "name" => Loc.T("Nombre"),
        _ => Loc.T("Recientes"),
    };

    /// <summary>
    /// The elements of <paramref name="app"/> (null: every app) in <paramref name="order"/>. Times are compared as
    /// instants: the apps write them with and without fractions of a second. Ties keep the engine's order.
    /// </summary>
    public static IReadOnlyList<TrayItem> Arranged(IEnumerable<TrayItem> items, string order, string? app = null)
    {
        var rows = items.Where(item => app is null || item.App == app).OrderByDescending(item => item.Pinned);
        if (order == "source") rows = rows.ThenBy(item => item.App, Comparer<string>.Create((a, b) => a == b ? 0 : Names.Compare(AppName(a), AppName(b))));
        if (order == "name") rows = rows.ThenBy(item => item.Label, Names.Comparer);
        return rows.ThenByDescending(item => Timestamps.Parse(order == "edited" ? item.UpdatedAt : item.ShownAt) ?? DateTimeOffset.MinValue).ToList();
    }
    /// <summary>The tags the engine keeps a decision with (`items_annotate`, `review`).</summary>
    public static readonly string[] ReviewTags = ["review:kept", "review:discarded"];

    /// <summary>Segoe Fluent Icons glyph for a kind (the Mac's SF Symbols in Tray.symbol).</summary>
    public static string Glyph(string kind, bool voice = false, bool favorite = false) => kind switch
    {
        "note" => voice ? "\uE720" : "\uE70B",
        "link" => favorite ? "\uE735" : "\uE71B",
        "idea" => "\uEA80",
        "sound" => "\uE767",
        _ => "\uE7C3",
    };

    public static string AppName(string app) => app switch
    {
        "nuun" => "nüün",
        "devyat" or "stalker" => "devyat",
        "soundbender" or "neun" => "neun",
        "clipper" => "Clipper",
        "atlas" => "Atlas",
        "kyu" => "Kyū",
        "fractos" => "Fractos",
        "navi" => "Navi",
        _ => app,
    };

    public static string KindName(string kind) => kind switch
    {
        "note" => Loc.T("Nota"),
        "link" => Loc.T("Enlace"),
        "idea" => Loc.T("Idea"),
        "sound" => Loc.T("Sonido"),
        _ => kind,
    };

    public static string KindsName(string kind) => kind switch
    {
        "note" => Loc.T("Notas"),
        "link" => Loc.T("Enlaces"),
        "idea" => Loc.T("Ideas"),
        "sound" => Loc.T("Sonidos"),
        _ => kind,
    };

    public static string TriggerName(string trigger) => trigger switch
    {
        "ui" => Loc.T("ventana"),
        "hotkey" => Loc.T("atajo"),
        "midi" => "MIDI",
        "menu" => Loc.T("menú"),
        "mcp" => Loc.T("agente"),
        "voice" => Loc.T("voz"),
        "automation" => Loc.T("automatización"),
        "import" => Loc.T("importado"),
        _ => trigger,
    };

    /// <summary>«devyat · MIDI · 13 dic 2026, 18:02»: the app, the trigger and the time, as far as they are known.</summary>
    public static string Origin(string app, string trigger, string at) =>
        string.Join(" · ", new[] { AppName(app), trigger.Length == 0 ? "" : TriggerName(trigger), at.Length == 0 ? "" : Timestamps.Label(at) }
            .Where(part => part.Length > 0));

    /// <summary>What a row calls an element: its label, or «Nota de voz sin texto» while its words have not come.</summary>
    public static string Label(TrayItem item) => item.UntranscribedVoice ? Loc.T("Nota de voz sin texto") : item.Label;

    /// <summary>«Navi» for a phone's note; «nüün · PC» for another device's that came through the account.</summary>
    public static string Source(TrayItem item)
    {
        if (item.Mobile) return AppName(item.App);
        if (item.Remote) return $"{AppName(item.App)} · {(item.RemoteName.Length == 0 ? Loc.T("otro dispositivo") : item.RemoteName)}";
        return AppName(item.App);
    }

    /// <summary>A row's origin; another device's leaves out its trigger, which was that device's.</summary>
    public static string Origin(TrayItem item) => item.Mobile || item.Remote
        ? string.Join(" · ", new[] { Source(item), item.ShownAt.Length == 0 ? "" : Timestamps.Label(item.ShownAt) }.Where(p => p.Length > 0))
        : Origin(item.App, item.Trigger, item.CreatedAt);

    /// <summary>
    /// The `set` of an annotation for tags typed by the person: comma separated, trimmed, up to 64 characters, and
    /// only those the element does not have. Null when there is nothing to add.
    /// </summary>
    public static IReadOnlyList<string>? TagsToAdd(string typed, IReadOnlyList<string> existing)
    {
        var tags = new List<string>();
        foreach (var part in typed.Split(','))
        {
            var tag = part.Trim();
            if (tag.Length > 64) tag = tag[..64];
            if (tag.Length > 0 && !existing.Contains(tag) && !tags.Contains(tag)) tags.Add(tag);
        }
        return tags.Count == 0 ? null : tags;
    }

    public static QuickEntry? Quick(string typed)
    {
        var text = typed.Trim();
        if (text.Length == 0) return null;
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && parts.All(IsWebUrl)) return new QuickEntry.Links(parts);
        return new QuickEntry.Text(text);
    }

    /// <summary>An `http` or `https` URL with a host and no credentials.</summary>
    public static bool IsWebUrl(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && uri.Host.Length > 0 && uri.UserInfo.Length == 0;

    /// <summary>Notas rápidas: what is not done, pinned first, then favorite links, then the engine's order.</summary>
    public static List<TrayItem> QuickItems(IEnumerable<TrayItem> items, int limit = 6)
    {
        static int Rank(TrayItem item) => item.Pinned ? 0 : item.Kind == "link" && item.Favorite ? 1 : 2;
        return items.Where(item => !item.Done).Select((item, index) => (item, index))
            .OrderBy(entry => Rank(entry.item)).ThenBy(entry => entry.index)
            .Select(entry => entry.item).Take(limit).ToList();
    }

    /// <summary>A group of the review: a project, or the app when the note has none.</summary>
    public sealed record ReviewGroup(string Title, bool Project, IReadOnlyList<TrayItem> Items);

    /// <summary>
    /// The notes to review as the person goes through them: by project when another app gave them one, then by app, what is
    /// pinned and then the latest first in each. Times are compared as instants: the apps write them with and without
    /// fractions of a second.
    /// </summary>
    public static IReadOnlyList<ReviewGroup> ReviewGroups(IEnumerable<TrayItem> items)
    {
        var ordered = items.OrderByDescending(item => item.Pinned)
            .ThenByDescending(item => Timestamps.Parse(item.ShownAt) ?? DateTimeOffset.MinValue).ToList();
        IEnumerable<ReviewGroup> Groups(bool project, Func<TrayItem, string> title) =>
            ordered.Where(item => item.Project.Length > 0 == project).GroupBy(title)
                .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new ReviewGroup(group.Key, project, group.ToList()));
        return [.. Groups(true, item => item.Project), .. Groups(false, item => AppName(item.App))];
    }

    /// <summary>The one after <paramref name="id"/>, back to the first after the last; null when there is no other.</summary>
    public static string? Following(string id, IReadOnlyList<string> ids)
    {
        var index = ids.ToList().IndexOf(id);
        return ids.Count > 1 && index >= 0 ? ids[(index + 1) % ids.Count] : ids.FirstOrDefault(other => other != id);
    }

    /// <summary>The engine's words for an annotation or deletion it refuses.</summary>
    public static string Explain(string code, string message) => code switch
    {
        "not_owner" => Loc.T("Es de otra app: nüün sólo le agrega anotaciones."),
        "not_found" => Loc.T("Ese elemento ya no está: se volvió a leer la Bandeja."),
        "items_unavailable" => Loc.T("No se encontró la carpeta de elementos de la suite en este equipo."),
        _ => message,
    };
}
