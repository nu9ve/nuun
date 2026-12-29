import Foundation

// Lo dicho (docs/features/day-and-search.md §2): what `speech_search` and `speech_lines` answer. Values only; the
// engine finds and the window shows.

/// One place where it was said.
public struct SpeechHit: Identifiable, Equatable, Sendable {
    public struct Part: Equatable, Sendable {
        public let text: String
        public let match: Bool
    }
    /// Its place among the lines of the video or the note.
    public let line: Int
    /// Seconds into the video; `nil` in a note.
    public let start: Double?
    public let parts: [Part]
    public var id: Int { line }
    public var text: String { parts.map(\.text).joined() }

    init(_ value: JSONValue) {
        line = Int(value["line"].double)
        start = value["start"] == .null ? nil : value["start"].double
        parts = value["parts"].array.map { Part(text: $0.array.first?.string ?? "", match: $0.array.last?.bool ?? false) }
    }
}

/// A video or a note with what was found in it.
public struct SpeechGroup: Identifiable, Equatable, Sendable {
    public let isNote: Bool
    /// The video in the index; it changes when its transcript does, so it is not the identity.
    public let clip: Int
    public let assetID: String
    public let app: String
    public let noteID: String
    public let name: String
    public let project: String
    public let camera: String
    public let voice: Bool
    /// A note's whole text.
    public let text: String
    /// When it was recorded or written, in seconds since the epoch.
    public let at: Double?
    public let duration: Double
    public let hits: [SpeechHit]
    /// All the matches; `hits` brings the first ones.
    public let count: Int

    public var id: String { isNote ? "note/\(app)/\(noteID)" : "video/\(assetID)/\(name)" }

    public init(_ value: JSONValue) {
        isNote = value["kind"].string == "note"
        clip = Int(value["clip"].double)
        assetID = value["asset_id"].string
        app = value["app"].string
        noteID = value["id"].string
        name = value["name"].string
        project = value["project"].string
        camera = value["camera"].string
        voice = value["voice"].bool
        text = value["text"].string
        at = value["at"] == .null ? nil : value["at"].double
        duration = value["duration"].double
        hits = value["hits"].array.map(SpeechHit.init)
        count = Int(value["count"].double)
    }

    /// A note's lines, numbered as its hits are.
    public var noteLines: [String] {
        text.split(whereSeparator: \.isNewline).map { $0.split(whereSeparator: \.isWhitespace).joined(separator: " ") }.filter { !$0.isEmpty }
    }
}

/// One answer of `speech_search`.
public struct SpeechPage: Equatable, Sendable {
    /// There was enough to look for: with a single letter nothing is searched.
    public var searched = false
    public var groups: [SpeechGroup] = []
    /// Videos and notes found; `groups` brings the first ones.
    public var found = 0
    public var projects: [String] = []
    /// How much there is to search.
    public var videos = 0
    public var notes = 0
    public var seconds = 0.0
    /// The index was made at least once.
    public var indexed = false
    /// How Clipper answered the last time: `ok`, `none` (not asked), `unavailable` or `failed`.
    public var clipper = ""
    /// Videos whose transcripts are only in Clipper's cache, on this Mac; 0 also when Clipper cannot say it.
    public var unsaved = 0

    public init() {}
    public init(_ value: JSONValue) {
        searched = value["searched"].bool
        groups = value["groups"].array.map(SpeechGroup.init)
        found = Int(value["found"].double)
        projects = value["projects"].array.map(\.string).sorted { $0.localizedStandardCompare($1) == .orderedAscending }
        videos = Int(value["videos"].double)
        notes = Int(value["notes"].double)
        seconds = value["seconds"].double
        indexed = !value["indexed_at"].string.isEmpty
        clipper = value["clipper"].string
        unsaved = Int(value["unsaved"].double)
    }
}

/// What the person asks for.
public struct SpeechFilter: Equatable, Sendable {
    public enum Kind: String, CaseIterable, Sendable { case all = "", video, note }
    public enum Span: Int, CaseIterable, Sendable { case always = 0, month = 30, quarter = 90, year = 365 }
    public var query = ""
    public var kind = Kind.all
    public var project = ""
    public var span = Span.always

    public init() {}
    public var narrowed: Bool { kind != .all || !project.isEmpty || span != .always }

    public func params(now: Double) -> [String: JSONValue] {
        var params: [String: JSONValue] = ["q": .string(query.trimmingCharacters(in: .whitespacesAndNewlines))]
        if kind != .all { params["kind"] = .string(kind.rawValue) }
        if !project.isEmpty { params["project"] = .string(project) }
        if span != .always { params["from"] = .number(now - Double(span.rawValue) * 86_400) }
        return params
    }
}

/// Everything said in one video (`speech_lines`), and where it is.
public struct SpeechClip: Equatable, Sendable {
    public struct Line: Identifiable, Equatable, Sendable {
        public let id: Int
        public let text: String
        public let start: Double
        public let end: Double
    }
    public let lines: [Line]
    /// The video on a connected disk; empty when there is none.
    public let path: String
    /// The disks that hold it.
    public let volumes: [String]

    public init(_ value: JSONValue) {
        lines = value["lines"].array.map { Line(id: Int($0["line"].double), text: $0["text"].string, start: $0["start"].double, end: $0["end"].double) }
        path = value["path"].string
        volumes = value["volumes"].array.map(\.string)
    }

    /// The line being said at `time`: the last one that began. `nil` before the first.
    public func line(at time: Double) -> Int? {
        // A player that jumped to a line may land a hair before it.
        var low = 0, high = lines.count
        while low < high {
            let middle = (low + high) / 2
            if lines[middle].start <= time + 0.05 { low = middle + 1 } else { high = middle }
        }
        return low == 0 ? nil : lines[low - 1].id
    }
}

public enum SpeechTime {
    /// «4:07» or «1:04:07», as a player shows it.
    public static func clock(_ seconds: Double) -> String {
        let whole = max(0, Int(seconds.isFinite ? seconds : 0))
        let minutes = whole / 60 % 60, rest = String(format: "%02d", whole % 60)
        return whole >= 3600 ? "\(whole / 3600):" + String(format: "%02d", minutes) + ":" + rest : "\(minutes):" + rest
    }
}
