import CoreGraphics
import Foundation
import Nu9veTheme
import Testing
@testable import NuunCore

@Suite struct DaysTests {
    static func json(_ text: String) -> JSONValue { try! JSONValue.parse(Data(text.utf8)) }
    /// 2026-12-19 16:00 UTC, on the hour.
    static let base = 1_797_696_000.0

    static func block(_ id: String, _ from: Double, _ to: Double, state: String = "saved", source: String = "camera", project: String = "a") -> JSONValue {
        let list: (String, JSONValue) = switch state {
        case "session": ("sessions", .array([.object(["session_id": .string(id)])]))
        case "note": ("notes", .array([.object(["app": .string("navi"), "id": .string(id)])]))
        case "card": ("units", .array([.string(id), .string(id + "-2")]))
        default: ("assets", .array([.string(id)]))
        }
        return .object(["source": .string(source), "state": .string(state), "start": .number(base + from * 60), "end": .number(base + to * 60),
                        "count": .integer(1), "project": .string(project), "waiting": .bool(project.isEmpty), "suggestion": .null, list.0: list.1])
    }
    static func outing(_ id: String, _ blocks: [JSONValue], projects: [String] = ["a"]) -> DayOuting {
        let values = blocks.map(DayBlock.init)
        return DayOuting(.object(["id": .string(id), "start": .number(values.map(\.start).min()!), "end": .number(values.map(\.end).max()!),
                                  "sources": .array([.string("camera"), .string("stalker")]), "projects": .array(projects.map(JSONValue.string)),
                                  "waiting": .integer(Int64(values.filter(\.waiting).count)), "blocks": .array(blocks)]))
    }

    @Test func readsWhatTheEngineAnswers() {
        let page = DaysPage(Self.json(#"""
        {"no_time": 9, "card": {"no_time": 1, "already": 4}, "outings": [{"id": "5", "start": 5, "end": 65, "sources": ["stalker", "note"], "projects": [], "waiting": 1, "blocks": [
          {"source": "stalker", "state": "session", "start": 5, "end": 65, "count": 1, "project": "", "waiting": true, "floating": true,
           "suggestion": {"name": "mercado", "country": "mx", "from": "camera", "minutes": 15}, "sessions": [{"session_id": "s", "path": "/x"}]},
          {"source": "note", "state": "note", "start": 9, "end": 9, "count": 1, "project": "", "title": "Hola", "suggestion": null, "notes": [{"app": "navi", "id": "n"}]}]}]}
        """#))
        #expect((page.noTime, page.cardNoTime, page.cardAlready) == (9, 1, 4))
        let blocks = page.outings[0].blocks
        #expect(blocks.map(\.id) == ["session/s", "note/navi/n"])
        #expect(blocks[0].suggestion == .init(name: "mercado", country: "mx", from: "camera", minutes: 15))
        #expect(blocks[0].assignable && blocks[0].waiting && blocks[0].floating && blocks[1].suggestion == nil)
        #expect(!DayBlock(Self.block("x", 0, 1)).assignable)
        #expect(page.outings[0].lanes.map(\.source) == ["stalker", "note"])
    }

    @Test func listsWhatAsksForAProjectOrIsOfOne() {
        var page = DaysPage()
        page.outings = [Self.outing("1", [Self.block("x", 0, 1)], projects: ["b"]), Self.outing("2", [Self.block("y", 0, 1, state: "card", project: "")], projects: [])]
        #expect(page.shown(waiting: false, project: "").count == 2)
        #expect(page.shown(waiting: true, project: "").map(\.id) == ["2"])
        #expect(page.shown(waiting: false, project: "b").map(\.id) == ["1"])
        #expect(page.projects == ["b"])
    }

    @Test func keepsTheOutingInViewWhenACardMovesItsStart() {
        let before = Self.outing("60", [Self.block("x", 60, 70)])
        var page = DaysPage()
        page.outings = [Self.outing("900", [Self.block("z", 900, 901)]), Self.outing("0", [Self.block("c", 0, 5, state: "card"), Self.block("x", 60, 70)])]
        #expect(page.following(before, in: page.outings)?.id == "0")
        #expect(page.following(nil, in: page.outings)?.id == "900")
        // What was in view left with the filter: the first one that shows.
        #expect(page.following(before, in: [page.outings[0]])?.id == "900")
        #expect(page.following(before, in: []) == nil)
    }

    @Test func theScaleFallsOnTheClocksHoursAndHoldsEverything() {
        let long = DayScale(Self.outing("1", [Self.block("x", 20, 40), Self.block("y", 300, 395)]), offset: -7 * 3600)
        #expect((long.start, long.end) == (Self.base, Self.base + 7 * 3600))
        #expect(long.ticks.count == 8)
        #expect(long.fraction(Self.base + 3.5 * 3600) == 0.5)
        // A single instant still has a scale to be drawn in.
        let one = DayScale(Self.outing("1", [Self.block("x", 0, 0)]), offset: 0)
        #expect(one.end > one.start && one.ticks.count == 2)
        // India is half an hour off: its hours are not UTC's.
        let half = DayScale(Self.outing("1", [Self.block("x", 20, 300)]), offset: 5.5 * 3600)
        #expect((half.start + 5.5 * 3600).truncatingRemainder(dividingBy: 3600) == 0)
    }

    @Test func blocksAreToScaleClickableAndNeverCoverEachOther() {
        let blocks = [Self.block("a", 0, 60), Self.block("b", 30, 31), Self.block("c", 62, 62), Self.block("d", 480, 480)].map(DayBlock.init)
        let outing = Self.outing("1", [Self.block("a", 0, 60), Self.block("d", 480, 480)])
        let scale = DayScale(outing, offset: 0)
        let places = scale.places(blocks, width: 480)
        #expect(places.map(\.id) == ["saved/a", "saved/b", "saved/c", "saved/d"])
        #expect(places[0] == .init(id: "saved/a", x: 0, width: 60, row: 0))
        #expect(places[1].row == 1 && places[1].width == 26)
        #expect(places[2].row == 0)
        // The last instant ends at the edge instead of leaving the lane.
        #expect(places[3].x + places[3].width == 480)
        for (index, one) in places.enumerated() {
            for other in places[(index + 1)...] where other.row == one.row { #expect(one.x + one.width <= other.x) }
        }
    }

    @Test(arguments: ThemeSkin.allCases, [false, true]) func projectsReadInEverySkin(skin: ThemeSkin, dark: Bool) {
        for preset in NuunTheme.presets {
            for era in [ThemeEra.original, .tinted] {
                let roles = ThemeRoles(skin: skin, dark: dark, base: preset.color, era: era)
                for index in DayInk.hues.indices {
                    #expect(DayInk.text(index, roles: roles).contrast(with: DayInk.tile(index, roles: roles)) >= 4.49, "\(skin) \(dark) \(era) \(index)")
                }
            }
        }
    }
}
