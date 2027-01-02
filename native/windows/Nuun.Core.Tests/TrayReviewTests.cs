using System.Text.Json.Nodes;
using Nuun.Core.CatchUp;
using Nuun.Core.Library;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>«Revisar notas» and Inicio's chip (pair of TrayTests and CatchupChipsTests on the Mac).</summary>
public class TrayReviewTests
{
    static TrayItem Note(string app, string id, string project, string at) => TrayItem.From(new JsonObject
    {
        ["app"] = app, ["id"] = id, ["kind"] = "note", ["text"] = "x", ["project"] = project, ["created_at"] = at, ["review"] = "pending",
    });

    [Fact]
    public void TheReviewGroupsByProjectThenAppAndGoesAround()
    {
        var groups = Tray.ReviewGroups([
            Note("stalker", "s1", "", "2026-12-20T10:00:00Z"), Note("navi", "n1", "", "2026-12-19T10:00:00Z"),
            // With and without fractions of a second, as the apps write them.
            Note("navi", "n2", "", "2026-12-21T10:00:00.250Z"), Note("stalker", "s2", "taller", "2026-12-18T10:00:00Z"),
        ]);
        Assert.Equal(["taller", "devyat", "Navi"], groups.Select(group => group.Title));
        Assert.Equal([true, false, false], groups.Select(group => group.Project));
        var ids = groups.SelectMany(group => group.Items).Select(item => item.ItemId).ToList();
        Assert.Equal(["s2", "s1", "n2", "n1"], ids);
        Assert.Equal("n1", Tray.Following("n2", ids));
        Assert.Equal("s2", Tray.Following("n1", ids));
        Assert.Null(Tray.Following("s1", ["s1"]));
        Assert.Equal("s2", Tray.Following("gone", ids));
    }

    [Fact]
    public void EveryListTakesTheChosenOrderAndApp()
    {
        static TrayItem Item(string app, string title, string created, string? updated = null, bool pinned = false) =>
            new() { App = app, ItemId = title, Title = title, CreatedAt = created, UpdatedAt = updated ?? created, Pinned = pinned };
        TrayItem[] items =
        [
            Item("navi", "nota 10", "2026-12-20T10:00:00Z", "2026-12-25T10:00:00Z"), Item("stalker", "Nota 2", "2026-12-21T10:00:00Z"),
            // The same second, with and without its fraction.
            Item("navi", "b", "2026-12-21T10:00:00.5Z"), Item("nuun", "fija", "2026-12-01T10:00:00Z", pinned: true),
        ];
        string[] Order(string order, string? app = null) => [.. Tray.Arranged(items, order, app).Select(item => item.Title)];
        // What is pinned leads in every order.
        Assert.Equal(["fija", "b", "Nota 2", "nota 10"], Order("recent"));
        Assert.Equal(["fija", "nota 10", "b", "Nota 2"], Order("edited"));
        // devyat, Navi: by the name the person reads.
        Assert.Equal(["fija", "Nota 2", "b", "nota 10"], Order("source"));
        Assert.Equal(["fija", "b", "Nota 2", "nota 10"], Order("name"));
        Assert.Equal(["b", "nota 10"], Order("recent", "navi"));
        Assert.Empty(Order("recent", "x"));
        // SoundBender is called neun now; its notes keep the id they had.
        Assert.Equal(["neun", "neun"], new[] { "soundbender", "neun" }.Select(Tray.AppName));
        // The engine is not asked for the app: it has no such filter.
        Assert.Equal(new TrayFilter().Parameters().ToJsonString(), new TrayFilter(App: "navi").Parameters().ToJsonString());
    }

    [Fact]
    public void TheReviewReadsItsStateAndItsFilter()
    {
        var page = TrayPageData.From(JsonNode.Parse("""
            {"items": [{"app": "navi", "id": "a", "kind": "note", "text": "x", "review": "kept"},
                       {"app": "navi", "id": "b", "kind": "note", "text": "y", "review": "pending"},
                       {"app": "stalker", "id": "c", "kind": "note", "text": "z"}],
             "facets": {"review": {"pending": 4, "since": "2026-12-19T00:00:00Z"}}}
            """));
        Assert.Equal((4, "2026-12-19T00:00:00Z"), (page.ToReview, page.ReviewSince));
        Assert.Equal(["kept", "pending", ""], page.Items.Select(item => item.Review));
        Assert.False(new TrayFilter().Parameters().ContainsKey("review"));
        Assert.Equal("pending", new TrayFilter(ToReview: true).Parameters()["review"]?.GetValue<string>());

        var review = NotesReview.From(page);
        Assert.Equal("Navi 2 · devyat 1", review.Detail);
        Assert.Equal(review, NotesReview.From(page));
        Assert.Equal(0, NotesReview.From(TrayPageData.Empty).Count);
    }

    [Fact]
    public void AChipCountsWhatItsRowsStandFor()
    {
        var chips = CatchUpChips.Chips([
            new("notes", CatchUpKind.Notes, CatchUpStatus.Review, false, 7),
            new("a", CatchUpKind.Stalker, CatchUpStatus.Auto, true), new("b", CatchUpKind.Stalker, CatchUpStatus.Auto, false),
        ]);
        Assert.Equal([CatchUpKind.Stalker, CatchUpKind.Notes], chips.Select(chip => chip.Kind));
        Assert.Equal(["1/2", "7"], chips.Select(chip => chip.CountLabel));
    }
}

/// <summary>The commit sheet of «Código» (pair of CodeProjectsTests on the Mac).</summary>
public class CodeCommitTests
{
    [Fact]
    public void WhatGitignoreCanTakeFromAFile()
    {
        Assert.Equal([".cache", ".cache/a"], CodeProjects.Folders(".cache/a/b.txt"));
        Assert.Empty(CodeProjects.Folders("solo.txt"));
        Assert.Equal("gz", CodeProjects.Ending("a/b.tar.gz"));
        Assert.Null(CodeProjects.Ending(".env"));
        Assert.Null(CodeProjects.Ending("a.b/Makefile"));
        Assert.Null(CodeProjects.Ending("x."));
    }

    [Fact]
    public void IgnoringPicksGitignoreOnlyWhenItIsNewInTheList()
    {
        static IReadOnlyList<JsonNode?> Files(params string[] paths) => paths.Select(path => (JsonNode?)new JsonObject { ["path"] = path }).ToList();
        var picks = CodeProjects.PicksAfterIgnore(Files("a.cs", "b.log"), Files(".gitignore", "a.cs"), new HashSet<string> { "a.cs", "b.log" });
        Assert.Equal([".gitignore", "a.cs"], picks.Order(StringComparer.Ordinal));
        // Already there and left out by the person: it stays out.
        Assert.Empty(CodeProjects.PicksAfterIgnore(Files(".gitignore", "b.log"), Files(".gitignore"), new HashSet<string> { "b.log" }));
    }

    [Theory]
    [InlineData("""{"remote": "x", "branch": "main", "behind": 0}""", true)]
    [InlineData("""{"remote": "x", "branch": "main", "behind": 2}""", false)]
    [InlineData("""{"remote": null, "branch": "main"}""", false)]
    [InlineData("""{"remote": "x", "branch": ""}""", false)]
    public void PushingNeedsARemoteAndNothingToPull(string repo, bool can) =>
        Assert.Equal(can, CodeProjects.CanPushAfterCommit(JsonNode.Parse(repo)));
}
