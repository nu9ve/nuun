using System.Text.Json.Nodes;
using Nuun.Core.Library;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>Dormant repos and the orders of «Código» (pair of CodeProjectsTests on the Mac).</summary>
public class CodeProjectsTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    /// <param name="days">Since its last commit; null: it has none.</param>
    static JsonNode Repo(string name, double? days, int ahead = 0, int behind = 0, int changes = 0) => new JsonObject
    {
        ["name"] = name, ["remote"] = "x", ["branch"] = "main", ["state"] = "ok", ["ahead"] = ahead, ["behind"] = behind, ["unstaged"] = changes,
        ["last_commit"] = days is { } age ? new JsonObject { ["time"] = Now.AddDays(-age).ToUnixTimeSeconds() } : null,
    };

    static IEnumerable<string> Names(IEnumerable<JsonNode?> repos) => repos.Select(repo => J.S(repo, "name"));

    [Fact]
    public void ARepoIsDormantAfterSixMonthsWithoutACommit()
    {
        Assert.False(CodeProjects.IsDormant(Repo("a", 179.9), Now));
        Assert.True(CodeProjects.IsDormant(Repo("a", 180.1), Now));
        // New, still without commits: it is not asleep.
        Assert.False(CodeProjects.IsDormant(Repo("a", null), Now));
    }

    [Fact]
    public void InicioLeavesTheDormantOutAndCountsThem()
    {
        JsonNode?[] repos = [Repo("viejo", 400, changes: 3), Repo("dormido", 300), Repo("al día", 1), Repo("nuevo", 2, ahead: 1), Repo("sin commits", null, changes: 1)];
        Assert.Equal(["nuevo", "sin commits"], Names(CodeProjects.QuickRows(repos, now: Now)));
        Assert.Equal(1, CodeProjects.DormantPending(repos, Now));
    }

    [Fact]
    public void EachOrderBreaksItsTiesByTheLatestCommit()
    {
        JsonNode?[] repos = [Repo("a", 9, ahead: 1), Repo("b", 3, ahead: 1), Repo("c", 1, changes: 2), Repo("d", 5, behind: 1), Repo("e", 7, changes: 8), Repo("clip 10", 7), Repo("Clip 2", 7)];
        Assert.Equal(["c", "b", "d", "Clip 2", "clip 10", "e", "a"], Names(CodeProjects.Sorted(repos, "recent")));
        Assert.Equal(["d", "b", "a", "c", "e"], Names(CodeProjects.Sorted(repos, "pending")).Take(5));
        Assert.Equal(["e", "c", "b", "d", "Clip 2", "clip 10", "a"], Names(CodeProjects.Sorted(repos, "changes")));
        Assert.Equal(["a", "b", "c", "Clip 2", "clip 10", "d", "e"], Names(CodeProjects.Sorted(repos, "name")));
        // Inicio opens by the latest, and takes the order the person chose.
        Assert.Equal(["c", "b", "d", "e", "a"], Names(CodeProjects.QuickRows(repos, now: Now)));
        Assert.Equal(["e", "c", "b", "d", "a"], Names(CodeProjects.QuickRows(repos, "changes", Now)));
    }

    [Fact]
    public void ActivosIsOfferedOnlyWhenItLeavesSomeOut()
    {
        static JsonNode Today(string name, double days) => new JsonObject { ["name"] = name, ["last_commit"] = new JsonObject { ["time"] = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeSeconds() } };
        string[] Filters(string chosen, params JsonNode?[] repos) => [.. CodeProjects.Offered(repos, chosen).Select(entry => entry.Filter)];
        Assert.Equal(["all"], Filters("all", Today("a", 1)));
        Assert.Equal(["all", "active"], Filters("all", Today("a", 1), Today("b", 300)));
        Assert.Equal(["all", "active"], Filters("active", Today("a", 1)));
        Assert.Equal(["a"], Names(new[] { Today("a", 1), Today("b", 300) }.Where(repo => CodeProjects.Matches(repo, "active"))));
    }

    [Fact]
    public void TheOrdersAreKeptAndAnUnknownOneIsTheDefault()
    {
        var saved = LibraryPreferences.Parse(new LibraryPreferences { CodeOrder = "changes", HomeCodeOrder = "pending", TrayOrder = "source" }.Serialize());
        Assert.Equal(("changes", "pending", "source"), (saved.CodeOrder, saved.HomeCodeOrder, saved.TrayOrder));
        var other = LibraryPreferences.Parse("""{"code_order": "x", "home_code_order": "name", "tray_order": 3}""");
        Assert.Equal(("recent", "recent", "recent"), (other.CodeOrder, other.HomeCodeOrder, other.TrayOrder));
    }
}
