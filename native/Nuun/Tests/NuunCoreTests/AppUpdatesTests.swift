import Foundation
import Nu9veUpdates
import Testing
@testable import Nuun

@MainActor struct AppUpdatesTests {
    private static let release = AvailableRelease(version: "9.9.9", buildDate: "2027-02-01")

    @Test func onlyTheInstalledAppAsksAlone() {
        #expect(AppUpdates.asksAlone(bundle: "app.nu9ve.media", environment: ["HOME": "/Users/ana"]))
        // `swift run`, the copy for its screens, and every QA folder.
        #expect(!AppUpdates.asksAlone(bundle: nil, environment: [:]))
        #expect(!AppUpdates.asksAlone(bundle: "app.nu9ve.media.screens", environment: [:]))
        for key in ["NU9VE_SANDBOX", "NU9VE_MEDIA_HOME", "NU9VE_AGENT_DIR"] {
            #expect(!AppUpdates.asksAlone(bundle: "app.nu9ve.media", environment: [key: "/tmp/qa"]), "\(key)")
        }
    }

    @Test func itReadsNuunsOwnReleasesAndOpensTheirPage() {
        #expect(AppUpdates.feed.owner == "nu9ve" && AppUpdates.feed.repo == "nuun" && AppUpdates.feed.product == "nuun")
        #expect(AppUpdates.downloads.absoluteString == "https://github.com/nu9ve/nuun/releases")
    }

    @Test func theNoticeComesOnceWaitsAndIsSkippedForGood() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("nuun-updates-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: folder) }
        let file = folder.appendingPathComponent(AppUpdates.fileName), release = Self.release
        nonisolated(unsafe) var now = 1_800_000_000.0
        func checker() -> UpdateChecker { UpdateChecker(installed: "0.3.0", file: file, now: { now }) { .newest(release) } }
        let first = checker()
        #expect(first.notice == nil)
        await first.checkIfDue()
        #expect(first.notice == release && AppUpdates.title(release).contains("9.9.9"))
        first.later()
        #expect(first.notice == nil && first.available == release)
        // The next launch remembers it, and asks again after three days.
        now += 2 * 86400
        #expect(checker().notice == nil)
        now += 86400 + 1
        let later = checker()
        #expect(later.notice == release)
        later.skip()
        now += 30 * 86400
        #expect(checker().notice == nil && checker().available == release)
    }

    @Test func turnedOffItAsksOnlyWhenThePersonDoes() async {
        let checker = UpdateChecker(installed: "0.3.0", file: nil) { .failed }
        checker.automatic = false
        await checker.checkIfDue()
        #expect(checker.phase == .idle && AppUpdates.said(checker.phase, installed: "0.3.0") == nil)
        await checker.check()
        #expect(checker.phase == .failed && AppUpdates.said(checker.phase, installed: "0.3.0") != nil)
        #expect(AppUpdates.said(.upToDate, installed: "0.3.0")?.contains("0.3.0") == true)
    }
}
