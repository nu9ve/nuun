using System.Text.Json.Nodes;
using Nuun.Core.Localization;

namespace Nuun.Core.Library;

/// <summary>
/// Biblioteca → Proyectos → Código (C1–C4, docs/features/code-projects.md): what `code_projects` returns, filtered,
/// ordered and summarized without a window. A port of NuunCore/CodeProjects.swift; the repo is the engine's JSON.
/// </summary>
public static class CodeProjects
{
    public static readonly string[] FilterKeys = ["all", "active", "push", "pull", "changes", "attention", "clean"];

    public static string FilterTitle(string filter) => filter switch
    {
        "active" => Loc.T("Activos"),
        "push" => Loc.T("Por subir"),
        "pull" => Loc.T("Por bajar"),
        "changes" => Loc.T("Con cambios"),
        "attention" => Loc.T("Por revisar"),
        "clean" => Loc.T("Al día"),
        _ => Loc.T("Todos"),
    };

    public static readonly string[] OrderKeys = ["recent", "pending", "changes", "name"];
    /// <summary>The ones Inicio's panel offers.</summary>
    public static readonly string[] HomeOrderKeys = ["recent", "pending", "changes"];

    public static (string Key, string Title)[] Orders =>
        [("recent", Loc.T("Últimos cambios")), ("pending", Loc.T("Pendientes primero")), ("changes", Loc.T("Más cambios")), ("name", Loc.T("Nombre"))];

    public static (string Key, string Title)[] HomeOrders =>
        [("recent", Loc.T("Recientes")), ("pending", Loc.T("Pendientes")), ("changes", Loc.T("Más cambios"))];

    /// <summary>
    /// A repo with no commit in this long is dormant: nothing fetches it by itself and Inicio leaves it out;
    /// «Actualizar todo» and its own «Traer» still do. A repo without commits yet is not dormant.
    /// </summary>
    public static readonly TimeSpan DormantAfter = TimeSpan.FromDays(180);

    public static bool IsDormant(JsonNode? repo, DateTimeOffset? now = null) =>
        LastCommit(repo) is > 0 and var last && (now ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds() / 1000.0 - last > DormantAfter.TotalSeconds;

    /// <summary>Commits to push, by the last fetch.</summary>
    public static int ToPush(JsonNode? repo) => J.I(repo, "ahead");
    /// <summary>Commits to pull, by the last fetch.</summary>
    public static int ToPull(JsonNode? repo) => J.I(repo, "behind");
    /// <summary>Staged, unstaged and untracked paths.</summary>
    public static int Changes(JsonNode? repo) => J.I(repo, "staged") + J.I(repo, "unstaged") + J.I(repo, "untracked");
    public static string State(JsonNode? repo) => J.S(repo, "state");
    public static bool HasRemote(JsonNode? repo) => !J.IsNull(repo, "remote");
    /// <summary>What nüün cannot settle by itself: a conflict, git failing, or a branch with no upstream.</summary>
    public static bool NeedsAttention(JsonNode? repo) => State(repo) is "conflict" or "error" or "no_upstream";

    public static bool Matches(JsonNode? repo, string filter) => filter switch
    {
        "active" => !IsDormant(repo),
        "push" => ToPush(repo) > 0,
        "pull" => ToPull(repo) > 0,
        "changes" => Changes(repo) > 0,
        "attention" => NeedsAttention(repo),
        "clean" => State(repo) == "clean",
        _ => true,
    };

    /// <summary>The filters with some repo, plus «Todos» and the chosen one; «Activos» only when it leaves some repo out.</summary>
    public static IReadOnlyList<(string Filter, int Count)> Offered(IReadOnlyList<JsonNode?> repos, string chosen) =>
        FilterKeys.Select(filter => (filter, repos.Count(repo => Matches(repo, filter))))
            .Where(entry => entry.filter == "all" || entry.filter == chosen
                || (entry.filter == "active" ? entry.Item2 < repos.Count : entry.Item2 > 0))
            .Select(entry => (entry.filter, entry.Item2)).ToList();

    public static bool MatchesQuery(JsonNode? repo, string query) =>
        string.IsNullOrWhiteSpace(query)
        || new[] { J.S(repo, "name"), J.S(repo, "key"), J.S(repo, "branch") }
            .Any(text => text.Contains(query.Trim(), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Seconds since 1970 of the last commit; 0 without one.</summary>
    public static double LastCommit(JsonNode? repo) => J.D(repo, "last_commit", "time");

    static int ByName(JsonNode? a, JsonNode? b) =>
        Names.Compare(J.S(a, "name"), J.S(b, "name"));

    /// <summary>The latest commit first, then the name.</summary>
    static int ByCommit(JsonNode? a, JsonNode? b) =>
        LastCommit(a) != LastCommit(b) ? LastCommit(b).CompareTo(LastCommit(a)) : ByName(a, b);

    static int Rank(JsonNode? repo)
    {
        if (NeedsAttention(repo)) return 0;
        if (ToPull(repo) > 0) return 1;
        if (ToPush(repo) > 0) return 2;
        if (Changes(repo) > 0) return 3;
        return 4;
    }

    /// <summary>
    /// By the last commit (default), what needs something first, the most uncommitted changes, or by name. Within a rank, or
    /// with the same changes, the latest commit leads.
    /// </summary>
    public static List<JsonNode?> Sorted(IEnumerable<JsonNode?> repos, string order)
    {
        Comparison<JsonNode?> compare = order switch
        {
            "pending" => (a, b) => Rank(a) != Rank(b) ? Rank(a).CompareTo(Rank(b)) : ByCommit(a, b),
            "changes" => (a, b) => Changes(a) != Changes(b) ? Changes(b).CompareTo(Changes(a)) : ByCommit(a, b),
            "name" => ByName,
            _ => ByCommit,
        };
        return repos.Order(Comparer<JsonNode?>.Create(compare)).ToList();
    }

    public enum Step { Commit, Pull, Push, Look }

    /// <summary>
    /// The one thing Inicio offers for a repo (18 dic): commit first when there are changes, since pushing would
    /// leave them out; then pull when it is only behind, push when it is only ahead; anything else is looked at.
    /// </summary>
    public static Step NextStep(JsonNode? repo)
    {
        var state = State(repo);
        if (Changes(repo) > 0 && state != "conflict") return Step.Commit;
        if (ToPull(repo) > 0 && ToPush(repo) == 0 && state != "conflict") return Step.Pull;
        if (ToPush(repo) > 0 && ToPull(repo) == 0 && state != "no_upstream") return Step.Push;
        return Step.Look;
    }

    static bool Pending(JsonNode? repo) => ToPull(repo) > 0 || ToPush(repo) > 0 || Changes(repo) > 0;

    /// <summary>Inicio's «Código»: active repos with changes, commits to pull or to push.</summary>
    public static List<JsonNode?> QuickRows(IEnumerable<JsonNode?> repos, string order = "recent", DateTimeOffset? now = null) =>
        Sorted(repos.Where(repo => !IsDormant(repo, now) && Pending(repo)), order);

    /// <summary>Repos left out of Inicio because they are dormant but have something pending.</summary>
    public static int DormantPending(IEnumerable<JsonNode?> repos, DateTimeOffset? now = null) =>
        repos.Count(repo => IsDormant(repo, now) && Pending(repo));

    /// <summary>«↓2 · ↑1 · 3 cambios · main».</summary>
    public static string QuickDetail(JsonNode? repo)
    {
        var parts = new List<string>();
        if (ToPull(repo) > 0) parts.Add($"↓{ToPull(repo)}");
        if (ToPush(repo) > 0) parts.Add($"↑{ToPush(repo)}");
        if (Changes(repo) > 0) parts.Add(Loc.Count(Changes(repo), "{0} cambio", "{0} cambios"));
        if (J.S(repo, "branch") is { Length: > 0 } branch) parts.Add(branch);
        return string.Join(" · ", parts);
    }

    /// <summary>«3 repos · 1 por bajar · 2 por subir»: a group's line (C3).</summary>
    public static string SummaryText(IReadOnlyCollection<JsonNode?> repos)
    {
        var parts = new List<string> { Loc.Count(repos.Count, "{0} repo", "{0} repos") };
        var pull = repos.Count(repo => ToPull(repo) > 0);
        var push = repos.Count(repo => ToPush(repo) > 0);
        var changes = repos.Count(repo => Changes(repo) > 0);
        var attention = repos.Count(NeedsAttention);
        if (pull > 0) parts.Add(Loc.F("{0} por bajar", pull));
        if (push > 0) parts.Add(Loc.F("{0} por subir", push));
        if (changes > 0) parts.Add(Loc.F("{0} con cambios", changes));
        if (attention > 0) parts.Add(Loc.F("{0} por revisar", attention));
        return string.Join(" · ", parts);
    }

    public static string Service(JsonNode? repo) => J.S(repo, "service") switch
    {
        "github" => "GitHub",
        "gitlab" => "GitLab",
        "none" => Loc.T("Sin remoto"),
        "local" => Loc.T("Remoto local"),
        _ => J.S(repo, "host"),
    };

    public static string Fetched(JsonNode? repo) =>
        J.D(repo, "last_fetch") > 0 ? Loc.F("Fetch {0}", Timestamps.Ago(J.D(repo, "last_fetch"))) : Loc.T("Sin fetch");

    /// <summary>A repo's state badge: its words and the role of its color; null when the state says nothing.</summary>
    public static (string Text, string Role)? StateBadge(JsonNode? repo) => State(repo) switch
    {
        "conflict" => (Loc.T("Conflicto"), "warning"),
        "error" => (Loc.T("Git no respondió"), "warning"),
        "no_upstream" => (Loc.T("Sin rama en el remoto"), "warning"),
        "no_remote" => (Loc.T("Sin remoto"), "muted"),
        "clean" => (Loc.T("Al día"), "success"),
        _ => null,
    };

    /// <summary>What git said the last time an action did not go through (CodeRepoNote).</summary>
    public static string NoteTitle(string reason) => reason switch
    {
        "needs_terminal" => Loc.T("Pide contraseña o llave: ábrelo en la terminal"),
        "diverged" => Loc.T("Las ramas divergieron: no se mezcla desde aquí"),
        "rejected" => Loc.T("El remoto tiene commits que faltan aquí: baja primero"),
        "local_changes" => Loc.T("Hay cambios sin commit que se pisarían"),
        "timeout" => Loc.T("El remoto no respondió a tiempo"),
        _ => Loc.T("Git no pudo hacerlo"),
    };

    /// <summary>Diverged or in conflict, or git asked for a password: the terminal settles it.</summary>
    public static bool OffersTerminal(JsonNode? repo, string reason) =>
        State(repo) is "diverged" or "conflict" || reason is "needs_terminal" or "diverged" or "rejected" or "local_changes";

    public static bool OffersEditor(JsonNode? repo, string reason) => State(repo) == "conflict" || reason == "local_changes";

    /// <summary>`github.com/owner/repo` → `github.com/owner`; a path key (Unix or Windows) has no owner.</summary>
    public static string? Owner(JsonNode? repo)
    {
        var key = J.S(repo, "key");
        if (key.StartsWith('/') || key.Contains('\\') || (key.Length > 1 && key[1] == ':')) return null;
        var parts = key.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 ? string.Join('/', parts[..^1]) : null;
    }

    public static string Parent(JsonNode? repo) => Path.GetDirectoryName(J.S(repo, "path")) ?? "";

    /// <summary>
    /// Repos that seem to go with the chosen ones (same folder, or same owner on the remote) and are in no group.
    /// Suggestions only: nothing is added by itself (decided 17 dic).
    /// </summary>
    public static List<string> Suggestions(IReadOnlySet<string> chosen, IReadOnlyList<JsonNode?> repos)
    {
        var picked = repos.Where(repo => chosen.Contains(J.S(repo, "key"))).ToList();
        if (picked.Count == 0) return [];
        var parents = picked.Select(Parent).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var owners = picked.Select(Owner).OfType<string>().ToHashSet();
        return Sorted(repos, "pending").Where(repo =>
                !chosen.Contains(J.S(repo, "key")) && J.IsNull(repo, "group")
                && (parents.Contains(Parent(repo)) || (Owner(repo) is { } owner && owners.Contains(owner))))
            .Select(repo => J.S(repo, "key")).ToList();
    }

    // ----- Commit (C4) -----

    /// <summary>`??`, `UU`, or staged/unstaged as «●·»: what git shows, staged first.</summary>
    public static string Mark(JsonNode? file)
    {
        if (J.B(file, "untracked")) return "??";
        if (J.B(file, "conflict")) return "UU";
        return (J.B(file, "staged") ? "●" : "·") + (J.B(file, "unstaged") ? "●" : "·");
    }

    /// <summary>
    /// What the sheet picks at first: what is staged, if anything is; otherwise every change but conflicts. Never
    /// what looks like a secret.
    /// </summary>
    public static HashSet<string> DefaultPicks(IReadOnlyList<JsonNode?> files)
    {
        var staged = files.Where(file => J.B(file, "staged") && !J.B(file, "secret_like")).ToList();
        var basis = staged.Count > 0 ? staged : files.Where(file => !J.B(file, "secret_like") && !J.B(file, "conflict")).ToList();
        return basis.Select(file => J.S(file, "path")).ToHashSet();
    }

    /// <summary>«Todos»: every change that does not look like a secret.</summary>
    public static HashSet<string> AllButSecrets(IReadOnlyList<JsonNode?> files) =>
        files.Where(file => !J.B(file, "secret_like")).Select(file => J.S(file, "path")).ToHashSet();

    /// <summary>Whether a picked path looks like a secret: then the commit needs an explicit «sí».</summary>
    public static bool PickedSecrets(IReadOnlyList<JsonNode?> files, IReadOnlySet<string> picked) =>
        files.Any(file => picked.Contains(J.S(file, "path")) && J.B(file, "secret_like"));

    /// <summary>The secret rule: nothing picked, no message, or a secret without the «sí» keeps «Hacer commit» off.</summary>
    public static bool CanCommit(IReadOnlyList<JsonNode?> files, IReadOnlySet<string> picked, string message, bool allowSecrets) =>
        picked.Count > 0 && !string.IsNullOrWhiteSpace(message) && (!PickedSecrets(files, picked) || allowSecrets);

    /// <summary>«Commit y subir»: a branch, a remote to push to and, as far as the last fetch knows, nothing to pull first.</summary>
    public static bool CanPushAfterCommit(JsonNode? repo) => HasRemote(repo) && ToPull(repo) == 0 && J.S(repo, "branch").Length > 0;

    /// <summary>What the two buttons do with the commit, or why it cannot be pushed from here.</summary>
    public static string PushHelp(JsonNode? repo)
    {
        if (!HasRemote(repo)) return Loc.T("Este repo no tiene remoto a donde subir");
        if (ToPull(repo) > 0) return Loc.T("El remoto tiene commits que faltan aquí: baja primero");
        return State(repo) == "no_upstream" ? Loc.T("La rama se crea en el remoto; nunca fuerza")
            : Loc.T("Sube también los commits que ya tenías pendientes; nunca fuerza");
    }

    /// <summary>
    /// The picks once .gitignore took something: what is still listed, plus .gitignore itself when it was not one of the
    /// changes yet, so it goes in this commit.
    /// </summary>
    public static HashSet<string> PicksAfterIgnore(IReadOnlyList<JsonNode?> before, IReadOnlyList<JsonNode?> after, IReadOnlySet<string> picked)
    {
        var known = before.Select(file => J.S(file, "path")).ToHashSet();
        return after.Select(file => J.S(file, "path"))
            .Where(path => picked.Contains(path) || (path == ".gitignore" && !known.Contains(path))).ToHashSet();
    }

    /// <summary>Every folder that holds <paramref name="path"/>, the outermost first: what «Toda la carpeta…» offers for .gitignore.</summary>
    public static IReadOnlyList<string> Folders(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Enumerable.Range(1, Math.Max(0, parts.Length - 1)).Select(count => string.Join('/', parts[..count])).ToList();
    }

    /// <summary>The name's ending as the engine reads it: none for `.env` or a name without a dot.</summary>
    public static string? Ending(string path)
    {
        var name = path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? path;
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[(dot + 1)..] : null;
    }

    /// <summary>The parameters of `code_project_commit`; `allow_secrets` only when the person said «sí».</summary>
    public static JsonObject CommitParameters(string path, string message, IEnumerable<string> picked, bool allowSecrets)
    {
        var parameters = new JsonObject
        {
            ["path"] = path,
            ["message"] = message,
            ["files"] = J.Array(picked.OrderBy(p => p, StringComparer.Ordinal)),
        };
        if (allowSecrets) parameters["allow_secrets"] = true;
        return parameters;
    }
}
