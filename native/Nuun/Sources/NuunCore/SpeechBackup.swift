import Foundation

// Backing up what Clipper transcribed (docs/features/day-and-search.md, B2): what `speech_backup_plan` answers and what
// the person leaves chosen of it. Values only.

public struct SpeechBackupPlan: Equatable, Sendable {
    /// What one engine heard in one video.
    public struct Version: Identifiable, Equatable, Sendable {
        public let id: String
        /// Of its files, as they were reviewed: the engine copies that and nothing else.
        public let digest: String
        public let words: Int
        public let model: String
        /// Seconds since the epoch.
        public let stored: Double
        public let files: Int
        public let bytes: Double
        public let excerpt: String

        init(_ value: JSONValue) {
            id = value["id"].string
            digest = value["digest"].string
            words = Int(value["words"].double)
            model = value["model"].string
            stored = value["stored_ms"].double / 1000
            files = Int(value["files"].double)
            bytes = value["bytes"].double
            excerpt = value["excerpt"].string
        }

        /// «mlx_whisper», without the model it ran.
        public var engine: String { model.split(separator: ":").first.map(String.init) ?? model }
    }

    public struct Video: Identifiable, Equatable, Sendable {
        public let id: String
        /// It is in the catalog.
        public let linked: Bool
        public let name: String
        public let project: String
        /// «2026/10»; empty when it is not known.
        public let month: String
        public let duration: Double
        public let versions: [Version]

        init(_ value: JSONValue) {
            linked = value["linked"].bool
            // The same name can be in both groups.
            id = (linked ? "a" : "b") + value["id"].string
            name = value["name"].string
            project = value["project"].string
            month = value["month"].string
            duration = value["duration"].double
            versions = value["versions"].array.map(Version.init)
        }

        /// The last one: what is shown of it before opening it.
        public var latest: Version? { versions.max { $0.stored < $1.stored } }
    }

    /// A month of the videos in the catalog, or all the ones that are not in it.
    public struct Section: Identifiable, Equatable, Sendable {
        public let linked: Bool
        public let month: String
        public let videos: [Video]
        public var id: String { linked ? "month/" + month : "loose" }
    }

    public struct Totals: Equatable, Sendable {
        public var videos = 0
        public var files = 0
        public var bytes = 0.0
        public var seconds = 0.0

        public init(_ videos: some Sequence<Video>) {
            for video in videos {
                self.videos += 1
                seconds += video.duration
                for version in video.versions { files += version.files; bytes += version.bytes }
            }
        }
    }

    public let archiveID: String
    public let archive: String
    public let online: Bool
    /// Free bytes there; `nil` when it is away.
    public let free: Double?
    public let videos: [Video]
    /// Versions where nobody speaks: never copied, only counted.
    public let silent: Int
    /// Versions that are already in the backup.
    public let saved: Int

    public init(_ value: JSONValue) {
        archiveID = value["archive"]["id"].string
        archive = value["archive"]["name"].string
        online = value["archive"]["online"].bool
        free = value["archive"]["free"] == .null ? nil : value["archive"]["free"].double
        videos = value["videos"].array.map(Video.init)
        silent = Int(value["silent"].double)
        saved = Int(value["saved"].double)
    }

    /// The months, the latest first, and then what is not in the catalog.
    public var sections: [Section] {
        let months = Dictionary(grouping: videos.filter(\.linked), by: \.month)
        let loose = videos.filter { !$0.linked }
        return months.keys.sorted(by: >).map { Section(linked: true, month: $0, videos: months[$0] ?? []) }
            + (loose.isEmpty ? [] : [Section(linked: false, month: "", videos: loose)])
    }

    /// The parameters of `speech_backup`: every version of the videos that were not taken out.
    public func params(without out: Set<String>) -> [String: JSONValue] {
        let versions = videos.filter { !out.contains($0.id) }.flatMap(\.versions)
        return ["archive": .string(archiveID),
                "versions": .array(versions.map { .object(["id": .string($0.id), "digest": .string($0.digest)]) })]
    }
}

public extension SpeechTime {
    /// «octubre de 2026» from «2026/10»; `nil` when it is not a month.
    static func month(_ text: String, locale: Locale = .current) -> String? {
        let parts = text.split(separator: "/").compactMap { Int($0) }
        guard parts.count == 2, (1...12).contains(parts[1]) else { return nil }
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .gmt
        guard let date = calendar.date(from: DateComponents(year: parts[0], month: parts[1], day: 15)) else { return nil }
        var style = Date.FormatStyle(locale: locale, calendar: calendar, timeZone: .gmt)
        style = style.month(.wide).year()
        return date.formatted(style)
    }
}
