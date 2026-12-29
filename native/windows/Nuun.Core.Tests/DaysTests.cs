using System.Text.Json.Nodes;
using Nu9ve.Theme;
using Nuun.Core.Ingest;
using Nuun.Core.Library;
using Nuun.Core.Theme;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>Jornadas: the pair of NuunCoreTests/DaysTests.swift, plus what the window sends and takes back.</summary>
public class DaysTests
{
    /// <summary>2026-12-19 16:00 UTC, on the hour.</summary>
    const double Base = 1_797_696_000;

    static JsonObject Block(string id, double from, double to, string state = "saved", string source = "camera", string project = "a")
    {
        var block = new JsonObject
        {
            ["source"] = source, ["state"] = state, ["start"] = Base + from * 60, ["end"] = Base + to * 60, ["count"] = 1,
            ["project"] = project, ["waiting"] = project.Length == 0, ["suggestion"] = null,
        };
        switch (state)
        {
            case "session": block["sessions"] = new JsonArray(new JsonObject { ["session_id"] = id }); break;
            case "note": block["notes"] = new JsonArray(new JsonObject { ["app"] = "navi", ["id"] = id }); break;
            case "card": block["units"] = new JsonArray(id, id + "-2"); break;
            default: block["assets"] = new JsonArray(id); break;
        }
        return block;
    }

    static DayOuting Outing(string id, JsonObject[] blocks, params string[] projects)
    {
        var values = blocks.Select(block => new DayBlock(block)).ToList();
        return new DayOuting(new JsonObject
        {
            ["id"] = id, ["start"] = values.Min(b => b.Start), ["end"] = values.Max(b => b.End), ["sources"] = new JsonArray("camera", "stalker"),
            ["projects"] = J.Array(projects), ["waiting"] = values.Count(b => b.Waiting), ["blocks"] = new JsonArray([.. blocks]),
        });
    }

    [Fact]
    public void ReadsWhatTheEngineAnswers()
    {
        var page = new DaysAnswer(JsonNode.Parse("""
        {"no_time": 9, "card": {"no_time": 1, "already": 4}, "outings": [{"id": "5", "start": 5, "end": 65, "sources": ["stalker", "note"], "projects": [], "waiting": 1, "blocks": [
          {"source": "stalker", "state": "session", "start": 5, "end": 65, "count": 1, "project": "", "waiting": true, "floating": true,
           "suggestion": {"name": "mercado", "country": "mx", "from": "camera", "minutes": 15}, "sessions": [{"session_id": "s", "path": "/x"}]},
          {"source": "note", "state": "note", "start": 9, "end": 9, "count": 1, "project": "", "title": "Hola", "suggestion": null, "notes": [{"app": "navi", "id": "n"}]}]}]}
        """));
        Assert.Equal((9, 1, 4), (page.NoTime, page.CardNoTime, page.CardAlready));
        var blocks = page.Outings[0].Blocks;
        Assert.Equal(["session/s", "note/navi/n"], blocks.Select(b => b.Id));
        Assert.Equal(new DaySuggestion("mercado", "mx", "camera", 15), blocks[0].Suggestion);
        Assert.True(blocks[0] is { Assignable: true, Waiting: true, Floating: true });
        Assert.Null(blocks[1].Suggestion);
        Assert.False(new DayBlock(Block("x", 0, 1)).Assignable);
        Assert.Equal(["stalker", "note"], page.Outings[0].Lanes.Select(lane => lane.Source));
    }

    [Fact]
    public void ListsWhatAsksForAProjectOrIsOfOne()
    {
        var page = new DaysAnswer([Outing("1", [Block("x", 0, 1)], "b"), Outing("2", [Block("y", 0, 1, "card", project: "")])]);
        Assert.Equal(2, page.Shown(false, "").Count);
        Assert.Equal(["2"], page.Shown(true, "").Select(o => o.Id));
        Assert.Equal(["1"], page.Shown(false, "b").Select(o => o.Id));
        Assert.Equal(["b"], page.Projects);
    }

    [Fact]
    public void KeepsTheOutingInViewWhenACardMovesItsStart()
    {
        var before = Outing("60", [Block("x", 60, 70)], "a");
        DayOuting[] now = [Outing("900", [Block("z", 900, 901)], "a"), Outing("0", [Block("c", 0, 5, "card"), Block("x", 60, 70)], "a")];
        Assert.Equal("0", DaysAnswer.Following(before, now)?.Id);
        Assert.Equal("900", DaysAnswer.Following(null, now)?.Id);
        // What was in view left with the filter: the first one that shows.
        Assert.Equal("900", DaysAnswer.Following(before, [now[0]])?.Id);
        Assert.Null(DaysAnswer.Following(before, []));
    }

    [Fact]
    public void TheScaleFallsOnTheClocksHoursAndHoldsEverything()
    {
        var scale = new DayScale(Outing("1", [Block("x", 20, 40), Block("y", 300, 395)], "a"), -7 * 3600);
        Assert.Equal((Base, Base + 7 * 3600), (scale.Start, scale.End));
        Assert.Equal(8, scale.Ticks.Count);
        Assert.Equal(0.5, scale.Fraction(Base + 3.5 * 3600));
        // A single instant still has a scale to be drawn in.
        var one = new DayScale(Outing("1", [Block("x", 0, 0)], "a"), 0);
        Assert.True(one.End > one.Start);
        Assert.Equal(2, one.Ticks.Count);
        // India is half an hour off: its hours are not UTC's.
        var half = new DayScale(Outing("1", [Block("x", 20, 300)], "a"), 5.5 * 3600);
        Assert.Equal(0, (half.Start + 5.5 * 3600) % 3600);
    }

    [Fact]
    public void BlocksAreToScaleClickableAndNeverCoverEachOther()
    {
        var blocks = new[] { Block("a", 0, 60), Block("b", 30, 31), Block("c", 62, 62), Block("d", 480, 480) }.Select(b => new DayBlock(b)).ToList();
        var scale = new DayScale(Outing("1", [Block("a", 0, 60), Block("d", 480, 480)], "a"), 0);
        var places = scale.Places(blocks, 480);
        Assert.Equal(["saved/a", "saved/b", "saved/c", "saved/d"], places.Select(p => p.Id));
        Assert.Equal(new DayPlace("saved/a", 0, 60, 0), places[0]);
        Assert.Equal((1, 26.0), (places[1].Row, places[1].Width));
        Assert.Equal(0, places[2].Row);
        Assert.Equal(2, DayScale.Rows(places));
        // The last instant ends at the edge instead of leaving the lane.
        Assert.Equal(480, places[3].X + places[3].Width);
        for (var i = 0; i < places.Count; i++)
            foreach (var other in places.Skip(i + 1).Where(p => p.Row == places[i].Row)) Assert.True(places[i].X + places[i].Width <= other.X);
    }

    public static TheoryData<ThemeSkin, bool> SkinsAndModes()
    {
        var data = new TheoryData<ThemeSkin, bool>();
        foreach (var skin in ThemeSkinInfo.All) { data.Add(skin, false); data.Add(skin, true); }
        return data;
    }

    [Theory]
    [MemberData(nameof(SkinsAndModes))]
    public void ProjectsReadInEverySkin(ThemeSkin skin, bool dark)
    {
        foreach (var preset in NuunTheme.Presets)
            foreach (var era in new[] { ThemeEra.Original, ThemeEra.Tinted })
            {
                var roles = ThemeRoles.From(skin, dark, preset.Color, era);
                for (var i = 0; i < DayInk.Hues.Count; i++)
                    Assert.True(DayInk.Text(i, roles).Contrast(DayInk.Tile(i, roles)) >= 4.49, $"{skin} {dark} {era} {i}");
            }
    }

    // ----- What the window sends and takes back -----

    [Fact]
    public void TheCardGoesWithTheProjectOfEachClipAndWithoutWhatStaysBehind()
    {
        var draft = new IngestDraft { Source = @"E:\", SourceKind = "card", Project = "lote", LoadedKey = "" };
        draft.Units =
        [
            new IngestUnit { Id = "1", Paths = ["DCIM/a.mp4"], CreatedAt = "2026-12-19T10:00:00", Category = "video", DetectedFamily = "sony" },
            new IngestUnit { Id = "2", Paths = ["DCIM/b.mp4"], Project = "otro", Camera = "dji-drone", DetectedFamily = "dji", Category = "video" },
            new IngestUnit { Id = "3", Paths = ["DCIM/c.thm"], Category = "support" },
            new IngestUnit { Id = "4", Paths = ["DCIM/d.mp4"], Category = "video", Discard = true },
        ];
        Assert.Null(DaysText.Card(draft, null)); // Not read yet.
        draft.LoadedKey = draft.SourceKey(null);
        var card = DaysText.Card(draft, null)!;
        Assert.Equal(["1", "2"], card.Select(clip => J.S(clip, "id")));
        Assert.Equal(("lote", "sony"), (J.S(card[0], "project"), J.S(card[0], "camera")));
        Assert.Equal(("otro", "dji-drone", "DCIM/b.mp4"), (J.S(card[1], "project"), J.S(card[1], "camera"), J.S(card[1], "path")));
        draft.SourceKind = "stalker";
        Assert.Null(DaysText.Card(draft, null));
    }

    [Fact]
    public void AnAssignmentRemembersWhatWasThereAndGivesBackOnlyWhatIsStillIts()
    {
        var done = new DayAssignment("mercado");
        Assert.True(done.IsEmpty);
        done.Remember([JsonNode.Parse("""{"session_id": "s1", "path": "/x", "tag": null}"""), JsonNode.Parse("""{"session_id": "s2", "tag": {"name": "viejo", "country": "mx"}}""")],
            JsonNode.Parse("""{"name": "mercado", "country": "mx"}"""));
        var tags = J.Arr(done.RestoreTags(), "tags");
        Assert.Equal(["s1", "s2"], tags.Select(tag => J.S(tag, "session_id")));
        Assert.True(J.IsNull(tags[0], "tag"));
        Assert.Equal("viejo", J.S(tags[1], "tag", "name"));
        Assert.Equal("mercado", J.S(tags[1], "expected", "name"));
        // The nodes are copies: asking twice does not fail for having a parent.
        Assert.Equal(2, J.Arr(done.RestoreTags(), "tags").Count);

        done.Units.AddRange([("1", ""), ("2", "a"), ("3", "")]);
        var back = done.RestoreUnits([new IngestUnit { Id = "1", Project = "mercado" }, new IngestUnit { Id = "2", Project = "mercado" }, new IngestUnit { Id = "3", Project = "cambiado" }]);
        Assert.Equal(["", "a"], back.Select(group => group.Project));
        Assert.Equal("1", Assert.Single(back[0].Ids));
    }

    [Fact]
    public void AFewSamplesAreSpreadAndOneSuggestionServesOnlyIfAllAgree()
    {
        var many = new DayBlock(new JsonObject { ["state"] = "saved", ["assets"] = J.Array(Enumerable.Range(0, 100).Select(i => $"a{i}")) });
        var samples = DaysText.Samples([many]);
        Assert.Equal((8, "a0", "a99"), (samples.Count, samples[0], samples[^1]));
        Assert.Equal(2, DaysText.Samples([new DayBlock(Block("x", 0, 1)), new DayBlock(Block("y", 0, 1))]).Count);

        DayBlock Suggesting(string? name) => new(new JsonObject
        {
            ["state"] = "session", ["suggestion"] = name is null ? null : new JsonObject { ["name"] = name, ["from"] = "manifest" },
        });
        Assert.Equal("a", DaysText.Suggestion([Suggesting("a"), Suggesting("a")])?.Name);
        Assert.Null(DaysText.Suggestion([Suggesting("a"), Suggesting("b")]));
        Assert.Null(DaysText.Suggestion([Suggesting("a"), Suggesting(null)]));
        Assert.Null(DaysText.Suggestion([]));
    }

    [Theory]
    [InlineData(45, "45 s")]
    [InlineData(300, "5 min")]
    [InlineData(303, "5 min 3 s")]
    [InlineData(3000, "50 min")]
    [InlineData(3900, "1 h 5 min")]
    [InlineData(7200, "2 h")]
    public void ALengthReadsAsATimeSpan(double seconds, string text) => Assert.Equal(text, DaysText.Length(seconds));
}
