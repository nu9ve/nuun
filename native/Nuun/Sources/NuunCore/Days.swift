import CoreGraphics
import Foundation
import Nu9veTheme

// Jornadas (docs/features/day-and-search.md §1): what was recorded in one outing, as the engine's `days` joins it.
// Values and the geometry of its timeline only; the window and the engine do the rest.

/// What one source kept recording for one project, or one devyat session.
public struct DayBlock: Identifiable, Equatable, Sendable {
    public struct Suggestion: Equatable, Sendable {
        public let name: String
        public let country: String
        /// Where it comes from: `manifest`, or the source of the nearest thing with a project.
        public let from: String
        public let minutes: Int
    }
    /// `camera`, `drone`, `360`, `audio`, `stalker`, `other` or `note`.
    public let source: String
    /// `saved` (backed up: never assigned from here), `session`, `note` or `card`.
    public let state: String
    /// Seconds since the epoch; both are the same when nobody says how long it lasted.
    public let start: Double
    public let end: Double
    public let count: Int
    public let project: String
    public let country: String
    /// Its time says no zone, so it was read as this Mac's.
    public let floating: Bool
    /// Asks for a project.
    public let waiting: Bool
    public let title: String
    public let suggestion: Suggestion?
    /// What it holds, one of the four: asset ids, sessions (`session_id`, `path`, `tag`), notes (`app`, `id`) or clips.
    public let assets: [String]
    public let sessions: [JSONValue]
    public let notes: [JSONValue]
    public let units: [String]

    /// Its first thing: the block keeps its id when others join it or it gets a project.
    public var id: String {
        switch state {
        case "session": "session/" + (sessions.first?["session_id"].string ?? "")
        case "note": "note/" + (notes.first.map { $0["app"].string + "/" + $0["id"].string } ?? "")
        case "card": "card/" + (units.first ?? "")
        default: "saved/" + (assets.first ?? "")
        }
    }
    public var assignable: Bool { state != "saved" }

    public init(_ value: JSONValue) {
        source = value["source"].string
        state = value["state"].string
        start = value["start"].double
        end = max(value["start"].double, value["end"].double)
        count = Int(value["count"].double)
        project = value["project"].string
        country = value["country"].string
        floating = value["floating"].bool
        waiting = value["waiting"].bool
        title = value["title"].string
        let near = value["suggestion"]
        suggestion = near["name"].string.isEmpty ? nil : Suggestion(
            name: near["name"].string, country: near["country"].string, from: near["from"].string, minutes: Int(near["minutes"].double))
        assets = value["assets"].array.map(\.string)
        sessions = value["sessions"].array
        notes = value["notes"].array
        units = value["units"].array.map(\.string)
    }
}

/// One outing: a stretch of recording without a long silence. It may go past midnight.
public struct DayOuting: Identifiable, Equatable, Sendable {
    public let id: String
    public let start: Double
    public let end: Double
    public let sources: [String]
    public let projects: [String]
    /// Blocks that ask for a project.
    public let waiting: Int
    public let blocks: [DayBlock]

    public init(_ value: JSONValue) {
        id = value["id"].string
        start = value["start"].double
        end = value["end"].double
        sources = value["sources"].array.map(\.string)
        projects = value["projects"].array.map(\.string)
        waiting = Int(value["waiting"].double)
        blocks = value["blocks"].array.map(DayBlock.init)
    }

    /// The lanes in the engine's order, each with its blocks.
    public var lanes: [(source: String, blocks: [DayBlock])] {
        sources.map { source in (source, blocks.filter { $0.source == source }) }
    }
    public var hasCard: Bool { blocks.contains { $0.state == "card" } }
}

/// One answer of `days`.
public struct DaysPage: Equatable, Sendable {
    public var outings: [DayOuting] = []
    /// Backed-up things whose camera did not say when.
    public var noTime = 0
    /// Clips of the card without a time, and those the backup already has.
    public var cardNoTime = 0
    public var cardAlready = 0

    public init() {}
    public init(_ value: JSONValue) {
        outings = value["outings"].array.map(DayOuting.init)
        noTime = Int(value["no_time"].double)
        cardNoTime = Int(value["card"]["no_time"].double)
        cardAlready = Int(value["card"]["already"].double)
    }

    public var projects: [String] {
        Set(outings.flatMap(\.projects)).sorted { $0.localizedStandardCompare($1) == .orderedAscending }
    }

    /// The outings a list shows: only those that ask for something, only those of a project, or all.
    public func shown(waiting: Bool, project: String) -> [DayOuting] {
        outings.filter { (!waiting || $0.waiting > 0) && (project.isEmpty || $0.projects.contains(project)) }
    }

    /// The outing to keep in view after reading again: the same one, else the one that now holds what it held (a card
    /// may give it an earlier start, and with it another id), else the first of `shown`.
    public func following(_ previous: DayOuting?, in shown: [DayOuting]) -> DayOuting? {
        guard let previous else { return shown.first }
        if let same = shown.first(where: { $0.id == previous.id }) { return same }
        let held = Set(previous.blocks.map(\.id))
        return shown.first { $0.blocks.contains { held.contains($0.id) } } ?? shown.first
    }
}

/// The scale of an outing's timeline: whole steps that hold everything in it, and where each block goes.
public struct DayScale: Equatable, Sendable {
    public let start: Double
    public let end: Double
    public let ticks: [Double]

    static let steps: [Double] = [5, 10, 15, 30, 60, 120, 180, 360, 720].map { $0 * 60 }
    static let mostTicks = 8.0

    /// `offset`: this Mac's seconds from UTC, so a step falls on the clock's own hours.
    public init(_ outing: DayOuting, offset: Double) {
        let from = outing.blocks.map(\.start).min() ?? outing.start
        let to = max(from, outing.blocks.map(\.end).max() ?? outing.end)
        func bounds(_ step: Double) -> (Double, Double) {
            let first = ((from + offset) / step).rounded(.down) * step - offset
            let last = ((to + offset) / step).rounded(.up) * step - offset
            return (first, max(last, first + step))
        }
        let step = Self.steps.first { step in let b = bounds(step); return (b.1 - b.0) / step <= Self.mostTicks } ?? Self.steps.last!
        (start, end) = bounds(step)
        ticks = Array(stride(from: start, through: end, by: step))
    }

    public func fraction(_ time: Double) -> CGFloat { CGFloat(min(max((time - start) / (end - start), 0), 1)) }

    public struct Place: Equatable, Sendable {
        public let id: String
        public let x: CGFloat
        public let width: CGFloat
        /// Blocks that would cover each other go one under the other.
        public let row: Int
    }

    /// Where a lane's blocks go in `width`: to scale, but never too narrow to click nor out of the lane.
    public func places(_ blocks: [DayBlock], width: CGFloat, smallest: CGFloat = 26, gap: CGFloat = 2) -> [Place] {
        var ends: [CGFloat] = []
        return blocks.sorted { $0.start < $1.start }.map { block in
            let from = fraction(block.start) * width
            let size = min(max(fraction(block.end) * width - from, smallest), max(width, smallest))
            let x = max(0, min(from, width - size))
            let row = ends.firstIndex { $0 + gap <= x } ?? ends.count
            if row == ends.count { ends.append(x + size) } else { ends[row] = x + size }
            return Place(id: block.id, x: x, width: size, row: row)
        }
    }
}

/// The color of each project of an outing: a tile with its name on it, readable in every skin. The name is always
/// written too, so the color only helps.
public enum DayInk {
    static let hues = ["#AF52DE", "#00A88F", "#FF9500", "#007AFF", "#FF2D55", "#34C759", "#5856D6"]
    static let tint = 0.28

    private static func hue(_ index: Int) -> ThemeColor { ThemeColor(hex: hues[index % hues.count])! }
    public static func tile(_ index: Int, roles: ThemeRoles) -> ThemeColor { roles.surface.mixed(with: hue(index), amount: tint) }
    /// Text and outline: at least 4.5:1 on the tile and on the skin's surfaces.
    public static func text(_ index: Int, roles: ThemeRoles) -> ThemeColor {
        hue(index).readable(on: [roles.canvas, roles.surface, roles.raised, tile(index, roles: roles)])
    }
}
