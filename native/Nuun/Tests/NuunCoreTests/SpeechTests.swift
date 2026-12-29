import Foundation
import Testing
@testable import NuunCore

@Suite struct SpeechTests {
    static func json(_ text: String) -> JSONValue { try! JSONValue.parse(Data(text.utf8)) }

    @Test func readsWhatTheEngineAnswers() {
        let page = SpeechPage(Self.json(#"""
        {"searched": true, "found": 2, "hits": 3, "projects": ["b", "a"], "videos": 4, "notes": 1, "seconds": 90.5, "indexed_at": "2026-12-27T00:00:00Z", "clipper": "ok",
         "groups": [
          {"kind": "video", "clip": 7, "asset_id": "x", "name": "C1.MP4", "project": "a", "camera": "sony", "at": 5, "duration": 40, "count": 2,
           "hits": [{"line": 3, "start": 0, "end": 4, "parts": [["Traje la ", false], ["batería", true]]}]},
          {"kind": "note", "app": "navi", "id": "n", "name": "Hola", "project": "", "voice": true, "at": null, "count": 1, "text": "Uno\r\n\n  dos   tres \n",
           "hits": [{"line": 1, "start": null, "end": null, "parts": [["dos", true], [" tres", false]]}]}]}
        """#))
        #expect((page.searched, page.found, page.videos, page.notes, page.indexed) == (true, 2, 4, 1, true))
        #expect(page.projects == ["a", "b"])
        let video = page.groups[0], note = page.groups[1]
        #expect((video.id, video.clip, video.count, video.at) == ("video/x/C1.MP4", 7, 2, 5))
        // The first second of a video is a time; a note has none.
        #expect(video.hits[0].start == 0 && note.hits[0].start == nil && note.at == nil)
        #expect(video.hits[0].text == "Traje la batería" && video.hits[0].parts.map(\.match) == [false, true])
        #expect(note.id == "note/navi/n" && note.noteLines == ["Uno", "dos tres"])
        #expect(note.noteLines[note.hits[0].line] == note.hits[0].text)
    }

    @Test func asksOnlyForWhatWasChosen() {
        var filter = SpeechFilter()
        filter.query = "  hola "
        #expect(filter.params(now: 0) == ["q": .string("hola")] && !filter.narrowed)
        filter.kind = .note; filter.project = "cine"; filter.span = .month
        #expect(filter.params(now: 30 * 86_400 + 5) == ["q": .string("hola"), "kind": .string("note"), "project": .string("cine"), "from": .number(5)])
        #expect(filter.narrowed)
    }

    @Test func followsTheVideoLineByLine() {
        let clip = SpeechClip(Self.json(#"{"path": null, "volumes": ["MEDIA"], "lines": [{"line": 0, "text": "a", "start": 2, "end": 4}, {"line": 1, "text": "b", "start": 4, "end": 6}, {"line": 2, "text": "c", "start": 20, "end": 21}]}"#))
        #expect(clip.path.isEmpty && clip.volumes == ["MEDIA"])
        #expect([0, 1.97, 3.9, 4, 10, 500].map { clip.line(at: $0) } == [nil, 0, 0, 1, 1, 2])
        #expect(SpeechClip(.object([:])).line(at: 5) == nil)
    }

    @Test func saysMinutesAsAPlayerDoes() {
        #expect([0, 7, 247.9, 3847, -1, .nan].map(SpeechTime.clock) == ["0:00", "0:07", "4:07", "1:04:07", "0:00", "0:00"])
    }
}

/// «Respaldar transcripciones»: what the engine offers and what is left chosen of it.
@Suite struct SpeechBackupTests {
    private func plan() -> SpeechBackupPlan {
        SpeechBackupPlan(SpeechTests.json(#"""
        {"archive": {"id": "m", "name": "MEDIA", "online": true, "free": 5}, "silent": 2, "saved": 1, "videos": [
          {"id": "x", "linked": true, "name": "C1.MP4", "project": "cine", "month": "2026/10", "duration": 60, "versions": [
            {"id": "x/1", "digest": "d1", "words": 4, "model": "mlx_whisper:org/uno", "stored_ms": 1000, "files": 6, "bytes": 100, "excerpt": "antes"},
            {"id": "x/2", "digest": "d2", "words": 9, "model": "elevenlabs:dos", "stored_ms": 2000, "files": 7, "bytes": 200, "excerpt": "después"}]},
          {"id": "y", "linked": true, "name": "C2.MP4", "project": "", "month": "2026/12", "duration": 30, "versions": [{"id": "y/1", "digest": "d3", "files": 6, "bytes": 10}]},
          {"id": "z", "linked": true, "name": "C3.MP4", "project": "", "month": null, "duration": 1, "versions": []},
          {"id": "x", "linked": false, "name": "viejo.mov", "project": "", "month": null, "duration": null, "versions": [{"id": "w/1", "digest": "d4", "files": 1, "bytes": 1}]}]}
        """#))
    }

    @Test func groupsByMonthAndKeepsApartWhatHasNoRecord() {
        let plan = plan()
        #expect((plan.archive, plan.online, plan.free, plan.silent, plan.saved) == ("MEDIA", true, 5, 2, 1))
        #expect(plan.sections.map(\.id) == ["month/2026/12", "month/2026/10", "month/", "loose"])
        #expect(Set(plan.videos.map(\.id)).count == 4)
        #expect(plan.videos[0].latest?.excerpt == "después" && plan.videos[0].latest?.engine == "elevenlabs")
        let away = SpeechBackupPlan(SpeechTests.json(#"{"archive": {"id": "m", "name": "MEDIA", "online": false, "free": null}, "videos": []}"#))
        #expect(away.free == nil && !away.online && away.sections.isEmpty)
    }

    @Test func copiesEveryVersionOfWhatWasLeftChosen() {
        let plan = plan(), out: Set = [plan.videos[1].id, plan.videos[3].id]
        let params = plan.params(without: out)
        #expect(params["archive"] == .string("m"))
        #expect(params["versions"]?.array.map(\.["id"].string) == ["x/1", "x/2"])
        #expect(params["versions"]?.array.map(\.["digest"].string) == ["d1", "d2"])
        let totals = SpeechBackupPlan.Totals(plan.videos.filter { !out.contains($0.id) })
        #expect((totals.videos, totals.files, totals.bytes, totals.seconds) == (2, 13, 300, 61))
    }

    @Test func saysTheMonth() {
        let spanish = Locale(identifier: "es_MX")
        #expect(SpeechTime.month("2026/10", locale: spanish) == "octubre de 2026" && SpeechTime.month("2026/01", locale: spanish) == "enero de 2026")
        #expect(["", "2026", "2026/13", "a/b"].allSatisfy { SpeechTime.month($0) == nil })
        #expect(SpeechPage(.object(["unsaved": .integer(3)])).unsaved == 3 && SpeechPage(.object(["unsaved": .null])).unsaved == 0)
    }
}
