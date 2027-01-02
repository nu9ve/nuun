import AppKit
import Nu9vePeriod
import Nu9veUpdates
import NuMacShell
import NuunCore
import SwiftUI

/// Finding out there is a newer nüün (nu9ve-updates-v1 §1.1): once a day it reads the public releases on GitHub, which
/// is the same request for everyone, and says so in the window. It downloads nothing: «Descargar…» opens the
/// releases page, and the disk of the new version installs over this copy.
enum AppUpdates {
    static let downloads = URL(string: "https://github.com/nu9ve/nuun/releases")!
    static let fileName = "updates.json"
    static let feed = GitHubFeed(owner: "nu9ve", repo: "nuun", product: "nuun")
    static var installed: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0" }

    /// Only the installed app asks alone: not `swift run`, the sandbox nor a copy made to look at its screens.
    static func asksAlone(bundle: String?, environment: [String: String]) -> Bool {
        bundle == "app.nu9ve.media" && environment["NU9VE_SANDBOX"] == nil && environment["NU9VE_MEDIA_HOME"] == nil
            && environment["NU9VE_AGENT_DIR"] == nil
    }

    @MainActor static func checker() -> UpdateChecker {
        let real = asksAlone(bundle: Bundle.main.bundleIdentifier, environment: ProcessInfo.processInfo.environment)
        return UpdateChecker(installed: installed, file: real ? Model.stateFolder.appendingPathComponent(fileName) : nil, automatic: real) {
            await feed.fetch()
        }
    }

    static func title(_ release: AvailableRelease) -> String { String(localized: "nüün \(release.version) está lista.") }

    /// What a check the person asked for said; nil before one.
    static func said(_ phase: UpdateChecker.Phase, installed: String) -> String? {
        switch phase {
        case .upToDate: String(localized: "Tienes la última versión, la \(installed).")
        case .failed: String(localized: "No se pudo buscar una versión nueva. Revisa tu conexión e inténtalo otra vez.")
        case .idle, .checking, .available: nil
        }
    }
}

/// Above the content, as the other notices, and it stops nothing. «Después» brings it back in three days. It never
/// shows while nüün copies, nor in the small importer.
struct UpdateNotice: View {
    let updates: UpdateChecker

    var body: some View {
        if let release = updates.notice {
            Nu9veBanner(.info, message: AppUpdates.title(release), actions: [
                Nu9veInlineAction("Descargar…") { updates.later(); NSWorkspace.shared.open(AppUpdates.downloads) },
                Nu9veInlineAction("Después") { updates.later() },
                Nu9veInlineAction("Omitir esta versión") { updates.skip() }
            ])
            .padding(.horizontal, 12).padding(.top, 8)
        }
    }
}

/// Acerca de: the newer version known, also when its notice was put off, or what the last check said.
struct UpdateLine: View {
    let updates: UpdateChecker
    /// Centered in Acerca de, and to the side in Ajustes.
    var centered = true
    @Environment(\.creatorPalette) private var palette

    var body: some View {
        VStack(alignment: centered ? .center : .leading, spacing: 6) {
            if let release = updates.available {
                text(AppUpdates.title(release)).foregroundStyle(palette.ink)
                Button("Descargar…") { NSWorkspace.shared.open(AppUpdates.downloads) }
                    .help("Abre la página de descargas. El disco nuevo se instala sobre esta copia.")
            } else {
                if let said = AppUpdates.said(updates.phase, installed: updates.installed) { text(said).foregroundStyle(palette.muted) }
                Button(updates.phase == .checking ? "Buscando…" : "Buscar actualizaciones") { Task { await updates.check() } }
                    .disabled(updates.phase == .checking)
                    .help("Lee la lista pública de versiones en GitHub. No se manda nada tuyo.")
            }
        }
        .buttonStyle(Nu9veButtonStyle())
        .accessibilityIdentifier("about.updates")
    }

    private func text(_ text: String) -> some View {
        Text(verbatim: text).font(.callout).multilineTextAlignment(centered ? .center : .leading).fixedSize(horizontal: false, vertical: true)
            .padding(.horizontal, centered ? 20 : 0)
    }
}

/// Ajustes › Versiones: whether nüün asks alone, and asking now.
struct UpdatesSettings: View {
    let updates: UpdateChecker

    var body: some View {
        SettingsPage("Versiones", symbol: "arrow.down.circle", id: "updates") { _ in
            Toggle("Avisar cuando haya una versión nueva", isOn: Binding(get: { updates.automatic }, set: { updates.automatic = $0 }))
            Text("nüün pregunta a GitHub una vez al día, sin mandar nada tuyo. Nunca descarga ni instala por su cuenta.")
                .font(.caption).foregroundStyle(.secondary)
            Divider()
            UpdateLine(updates: updates, centered: false)
        }
    }
}
