using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Nuun.Core.Library;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>Lo dicho: the pair of NuunCoreTests/SpeechTests.swift, plus the marks and the words Windows writes itself.</summary>
public class SpeechTests
{
    /// <summary>A line with what is marked between brackets.</summary>
    static string Marked(IEnumerable<SpeechPart> parts) => string.Concat(parts.Select(part => part.Match ? $"[{part.Text}]" : part.Text));

    static SpeechAnswer Answer(int videos = 0, int notes = 0, string clipper = "ok", bool searched = true, double seconds = 0, int? unsaved = null) => new(new JsonObject
    {
        ["searched"] = searched, ["groups"] = new JsonArray(), ["videos"] = videos, ["notes"] = notes, ["seconds"] = seconds, ["clipper"] = clipper, ["unsaved"] = unsaved,
    });

    [Fact]
    public void ReadsWhatTheEngineAnswers()
    {
        var page = new SpeechAnswer(JsonNode.Parse("""
        {"searched": true, "found": 2, "hits": 3, "projects": ["b", "a"], "videos": 4, "notes": 1, "seconds": 90.5, "indexed_at": "2026-12-27T00:00:00Z", "clipper": "ok",
         "groups": [
          {"kind": "video", "clip": 7, "asset_id": "x", "name": "C1.MP4", "project": "a", "camera": "sony", "at": 5, "duration": 40, "count": 2,
           "hits": [{"line": 3, "start": 0, "end": 4, "parts": [["Traje la ", false], ["batería", true]]}]},
          {"kind": "note", "app": "navi", "id": "n", "name": "Hola", "project": "", "voice": true, "at": null, "count": 1, "text": "Uno\r\n\n  dos   tres \n",
           "hits": [{"line": 1, "start": null, "end": null, "parts": [["dos", true], [" tres", false]]}]}]}
        """));
        Assert.True(page is { Searched: true, Found: 2, Videos: 4, Notes: 1, Seconds: 90.5, Indexed: true, Clipper: "ok" });
        Assert.Equal(["a", "b"], page.Projects);
        var (video, note) = (page.Groups[0], page.Groups[1]);
        Assert.Equal(("video/x/C1.MP4", 7, 2, (double?)5, (int?)3), (video.Id, video.Clip, video.Count, video.At, video.FirstLine));
        // The first second of a video is a time; a note has none.
        Assert.Equal(0, video.Hits[0].Start);
        Assert.Null(note.Hits[0].Start);
        Assert.Null(note.At);
        Assert.Equal("Traje la batería", video.Hits[0].Text);
        Assert.Equal("Traje la [batería]", Marked(video.Hits[0].Parts));
        Assert.Equal("note/navi/n", note.Id);
        Assert.Equal(["Uno", "dos tres"], note.NoteLines);
        Assert.Equal(note.NoteLines[note.Hits[0].Line], note.Hits[0].Text);
    }

    [Fact]
    public void AnEmptyAnswerSaysNothing()
    {
        Assert.True(SpeechAnswer.Empty is { Searched: false, Indexed: false, Found: 0, Clipper: "", Groups.Count: 0 });
    }

    [Fact]
    public void AsksOnlyForWhatWasChosen()
    {
        var filter = new SpeechFilter("  hola ");
        Assert.Equal("""{"q":"hola"}""", filter.Parameters(0).ToJsonString());
        Assert.False(filter.Narrowed);
        filter = filter with { Kind = SpeechKind.Note, Project = "cine", Span = SpeechSpan.Month };
        var asked = filter.Parameters(30 * 86_400 + 5);
        Assert.Equal(("hola", "note", "cine", 5.0, 4), (J.S(asked, "q"), J.S(asked, "kind"), J.S(asked, "project"), J.D(asked, "from"), asked.Count));
        Assert.True(filter.Narrowed);
        Assert.Equal(new SpeechFilter("  hola "), filter.Wide);
    }

    [Fact]
    public void FollowsTheVideoLineByLine()
    {
        var clip = new SpeechClip(JsonNode.Parse("""
        {"path": null, "volumes": ["MEDIA", "MEDIA"], "lines": [{"line": 0, "text": "a", "start": 2, "end": 4}, {"line": 1, "text": "b", "start": 4, "end": 6}, {"line": 2, "text": "c", "start": 20, "end": 21}]}
        """));
        Assert.Equal("", clip.Path);
        Assert.Equal(["MEDIA"], clip.Volumes);
        Assert.Equal([null, 0, 0, 1, 1, 2], new[] { 0, 1.97, 3.9, 4, 10, 500 }.Select(clip.LineAt));
        Assert.Equal(20, clip.StartOf(2));
        Assert.Null(clip.StartOf(9));
        Assert.Null(new SpeechClip(new JsonObject()).LineAt(5));
    }

    [Fact]
    public void OpensTheVideoWithWindowsSeparators() =>
        Assert.Equal(@"E:\media\001_raw\a\_C1.MP4", new SpeechClip(new JsonObject { ["path"] = @"E:\media\001_raw/a/_C1.MP4" }).Path);

    [Fact]
    public void SaysMinutesAsAPlayerDoes() =>
        Assert.Equal(["0:00", "0:07", "4:07", "1:04:07", "0:00", "0:00"], new[] { 0, 7, 247.9, 3847, -1, double.NaN }.Select(SpeechText.Clock));

    [Theory]
    // Neither accents nor capitals matter, on either side; a word finds the ones that begin the same.
    [InlineData("bateria", "Las BATERÍAS y la batería.", "Las [BATERÍAS] y la [batería].")]
    [InlineData("BATERÍA", "sin bateria", "sin [bateria]")]
    [InlineData("nino", "El niño y los niños", "El [niño] y los [niños]")]
    [InlineData("luz", "contraluz", "contraluz")]
    // Under three letters, only the whole word.
    [InlineData("la", "la lana", "[la] lana")]
    // Several words, wherever they are, even when only one is in this line.
    [InlineData("luz mercado", "Mercado sin luz", "[Mercado] sin [luz]")]
    [InlineData("luz mercado", "Mercado", "[Mercado]")]
    // Quotes, of any kind: the phrase as it is, and not its beginning.
    [InlineData("\"la luz\"", "la luz, luz la, la luzca", "[la luz], luz la, la luzca")]
    [InlineData("«la luz» cla", "La  luz clara", "[La  luz] [clara]")]
    [InlineData("“la luz”", "la, luz", "[la, luz]")]
    // Nothing typed is an operator, and signs are not words.
    [InlineData("a-7s", "la A-7S III", "la [A-7S] III")]
    [InlineData("- *", "a - b * c", "a - b * c")]
    // One letter is not enough.
    [InlineData("a", "a la a", "a la a")]
    [InlineData("", "nada", "nada")]
    public void MarksWhatWasLookedFor(string typed, string text, string marked) => Assert.Equal(marked, Marked(new SpeechQuery(typed).Mark(text)));

    [Fact]
    public void MarksAccentsWrittenApartAndKeepsTheText()
    {
        const string text = "Que\u0301 bateri\u0301a 🎥 más";
        var parts = new SpeechQuery("bateria mas").Mark(text);
        Assert.Equal(text, string.Concat(parts.Select(part => part.Text)));
        Assert.Equal(["bateri\u0301a", "más"], parts.Where(part => part.Match).Select(part => part.Text));
        // Two that cover each other are one piece.
        Assert.Equal("[batería]", Marked(new SpeechQuery("bat batería").Mark("batería")));
    }

    [Fact]
    public void FindsOnlyWithEverythingAskedFor()
    {
        var query = new SpeechQuery("luz mercado");
        Assert.True(query.Finds("La luz del Mercado"));
        Assert.False(query.Finds("La luz"));
        Assert.False(new SpeechQuery("").Finds("La luz"));
    }

    [Fact]
    public void BeginsALongLineNearTheMatch()
    {
        var text = string.Concat(Enumerable.Repeat("palabra ", 30));
        var near = SpeechText.Near(new SpeechQuery("luz").Mark(text + "luz del día"));
        Assert.Equal("…" + string.Concat(Enumerable.Repeat("palabra ", 4)) + "[luz] del día", Marked(near));
        var brief = new SpeechQuery("luz").Mark("Traje la luz");
        Assert.Same(brief, SpeechText.Near(brief));
        // Without a match there is nothing to be near of.
        var plain = new SpeechQuery("sol").Mark(text);
        Assert.Same(plain, SpeechText.Near(plain));
    }

    [Fact]
    public void EachStateHasItsPage()
    {
        SpeechShows Shows(SpeechAnswer answer, bool live = true, bool loaded = true, bool failed = false, bool unsupported = false) =>
            SpeechText.Shows(answer, live, loaded, failed, unsupported);
        Assert.Equal(SpeechShows.NoEngine, Shows(Answer(1), live: false));
        Assert.Equal(SpeechShows.Loading, Shows(SpeechAnswer.Empty, loaded: false));
        Assert.Equal(SpeechShows.Failed, Shows(SpeechAnswer.Empty, loaded: false, failed: true));
        Assert.Equal(SpeechShows.Unsupported, Shows(SpeechAnswer.Empty, loaded: false, failed: true, unsupported: true));
        Assert.Equal(SpeechShows.Nothing, Shows(Answer()));
        Assert.Equal(SpeechShows.Ask, Shows(Answer(notes: 1, searched: false)));
        Assert.Equal(SpeechShows.NotFound, Shows(Answer(1)));
    }

    [Fact]
    public void WithoutClipperItSaysSoAndNotesStillCount()
    {
        var notes = Answer(notes: 3, clipper: "unavailable");
        Assert.Equal("Se puede buscar en 0 videos y 3 notas.", SpeechText.Reach(notes));
        Assert.Contains("tus notas", SpeechText.Clipper(notes));
        Assert.Contains("respaldo", SpeechText.Clipper(Answer(videos: 2, clipper: "unavailable")));
        Assert.Contains("Clipper", SpeechText.Nothing(Answer(clipper: "unavailable"), indexing: false));
        Assert.Equal("Leyendo tus transcripciones…", SpeechText.Nothing(Answer(clipper: "unavailable"), indexing: true));
        Assert.Null(SpeechText.Clipper(Answer(1)));
        Assert.Null(SpeechText.Clipper(Answer(1, clipper: "none")));
        Assert.Equal("Se puede buscar en 1 video (1 h) y 1 nota.", SpeechText.Reach(Answer(1, 1, seconds: 3600)));
    }

    [Fact]
    public void WhatHasNoBackupIsSaidWithWhyNot()
    {
        Assert.Contains("pide Clipper", SpeechText.Backup(Answer(1, clipper: "unavailable")));
        Assert.StartsWith("La transcripción de 1 video", SpeechText.Backup(Answer(1, unsaved: 1)));
        Assert.StartsWith("Las transcripciones de 3 videos", SpeechText.Backup(Answer(4, unsaved: 3)));
        // All of it has a backup, or this Clipper does not say.
        Assert.Null(SpeechText.Backup(Answer(1, unsaved: 0)));
        Assert.Null(SpeechText.Backup(Answer(1)));
    }

    [Fact]
    public void NotFindingItSaysWhy()
    {
        Assert.Contains("videos transcritos", SpeechText.NotFound(Answer(notes: 1), new SpeechFilter("x", SpeechKind.Video)));
        Assert.Contains("notas", SpeechText.NotFound(Answer(1), new SpeechFilter("x", SpeechKind.Note)));
        Assert.Contains("filtros", SpeechText.NotFound(Answer(1, 1), new SpeechFilter("x", SpeechKind.Note)));
        Assert.Contains("menos palabras", SpeechText.NotFound(Answer(1), new SpeechFilter("x")));
    }

    [Fact]
    public void SaysWhichDiskToConnect()
    {
        static SpeechClip On(params string[] volumes) => new(new JsonObject { ["volumes"] = J.Array(volumes) });
        Assert.Equal("Conecta MEDIA para ver el video.", SpeechText.Missing(On("MEDIA")));
        Assert.Equal("Conecta A, B o C para ver el video.", SpeechText.Missing(On("A", "B", "C")));
        Assert.Contains("ningún disco", SpeechText.Missing(On()));
    }

    /// <summary>The reader does not keep them, and reading the index again is not a change the window has to draw.</summary>
    [Theory]
    [InlineData("speech_search")]
    [InlineData("speech_lines")]
    [InlineData("speech_refresh")]
    public void AsksTheEngineInOneShot(string method) => Assert.True(LiveEngineCalls.AnsweredOnce(method));
}
