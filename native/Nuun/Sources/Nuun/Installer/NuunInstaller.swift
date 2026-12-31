import Foundation
import Nu9veStage
import Nu9veTheme
import NuunCore
import SwiftUI

/// nüün installs itself: opened from its disk image it shows the platform board instead of the menu bar item. The copy,
/// the window and the music are the core's (`Nu9veStage`); here go the words, the drawing and what has to end first.
/// The Spanish texts are the ones of the Windows Setup (native/windows/Nuun.Setup/NuunSetup.cs). The English ones go
/// beside them and not in Localizable.strings, as in the core's page: the board needs words that fit its flaps.
@MainActor enum NuunInstaller {
    static let variable = "NUUN_INSTALLER"
    static let modern = "moderno", poster = "cartel"

    /// What this launch installs, or nil to open the app. It reads and writes nothing of the person's.
    static func offered() -> SelfInstall? {
        SelfInstall.offered(app: "nüün", file: "nuun", formerly: ["n creator utils", "Nu9ve Media"], variable: variable)
    }

    /// The art and the music that build_media_app.py takes from the Windows Setup, one folder per style.
    static var assets: URL? { Bundle.main.url(forResource: "Installer", withExtension: nil) }

    static func run(_ install: SelfInstall, assets: URL) {
        // Read without migrating: nothing is saved until it is installed.
        let icon = NuunAppearance.record(UserDefaults.standard.data(forKey: NuunAppearance.key) ?? Data()).icon
        StageInstaller.run(install, spec(assets, first: icon, before: { install.running() == nil ? nil : open($0) }, keep: keep),
                           silent: ProcessInfo.processInfo.environment["\(variable)_SILENT"] != nil)
    }

    /// The poster is nüün's original icon (nu9ve-icon-v1 §3); the steel board goes with the Bender.
    static func icon(_ style: String) -> AppIconStyle { style == poster ? .original : .bender }

    /// The app's own icon of that style; outside the bundle, the small one of the Windows Setup.
    private static func picture(_ style: String, in folder: URL) -> URL {
        Bundle.main.url(forResource: icon(style) == .original ? "AppIconOriginal" : "AppIcon", withExtension: "icns") ?? folder.appendingPathComponent("icono.png")
    }

    /// It may be in the middle of a copy, and quitting cancels it: the installer never asks it to quit.
    static func open(_ say: StageLanguage) -> StageWait {
        StageWait(title: say("nüün está abierto", "nüün is open"),
                  text: say("Puede estar copiando, así que yo no lo cierro. Elige Salir en su ícono de la barra de menús, y sigo aquí mismo.",
                            "It may be copying, so I won’t quit it. Choose Quit in its menu bar icon, and I’ll go on from here."))
    }

    static func spec(_ assets: URL, first: AppIconStyle = .default, language say: StageLanguage = .of(.main), before: (@MainActor (StageLanguage) -> StageWait?)? = nil,
                     keep: (@MainActor (StageStyle) -> Void)? = nil) -> StageSpec {
        let selection = BoardScene.Selection(say)
        func page(_ language: StageLanguage) -> StageSpec {
            selection.language = language
            return board(assets, first: first, selection: selection, before: { before?(language) }, keep: keep)
        }
        var spec = page(say)
        spec.languagePicker = (BoardScene.languages, page)
        return spec
    }

    private static func board(_ assets: URL, first: AppIconStyle, selection: BoardScene.Selection,
                              before: @escaping @MainActor () -> StageWait?, keep: (@MainActor (StageStyle) -> Void)?) -> StageSpec {
        let say = selection.language
        func style(_ id: String, _ label: String, bpm: Double, _ look: StageLook) -> StageStyle {
            let folder = assets.appendingPathComponent(id, isDirectory: true), printed = id == poster
            return StageStyle(id: id, label: label, look: look, track: StageTrack(folder: folder, bpm: bpm), open: say("Abrir nüün", "Open nüün"), picture: picture(id, in: folder), pads: BoardScene.pads) {
                BoardScene.painter(folder, printed: printed, selection: selection)
            }
        }
        var spec = StageSpec(
            language: say,
            styles: [
                style(modern, say("Moderno", "Modern"), bpm: 112, StageLook(ink: 0xF3EFE6, paper: 0x18191B, accent: 0xFFB23E, line: 0x6D7276, selected: 0x3B2D14,
                                                              go: (0xFFC96B, 0xF2A42C, 0x241600), radius: 4, titleFont: "DINAlternate-Bold", titleSize: 29)),
                style(poster, say("Cartel", "Poster"), bpm: 126, StageLook(ink: 0x141414, paper: 0xEEEAE0, accent: 0x141414, line: 0x8A8577, selected: 0xF6D79C,
                                                           go: (0x141414, 0x141414, 0xF4F0E6), radius: 0, titleFont: "Helvetica-Bold", titleSize: 28))
            ],
            first: first == .original ? poster : modern,
            size: BoardScene.size, page: BoardScene.page, buttons: BoardScene.buttons,
            what: say("Trae tus fotos y videos, los respalda y los deja listos.", "It brings in your photos and videos, backs them up and gets them ready."),
            facts: [StageFact(say("Tus datos", "Your data"), say("Tus archivos y tu catálogo no se tocan", "Your files and your catalog are not touched"))],
            details: [
                StageFact(say("Si ya lo tienes", "If you have it"),
                          say("La versión nueva reemplaza a la anterior. Si está abierto, espero a que lo cierres: puede estar copiando y yo no lo corto.",
                              "The new version replaces the old one. If it is open, I wait until you quit it: it may be copying and I won’t cut it off.")),
                StageFact(say("Tus datos", "Your data"), say("Tus archivos, tu catálogo y tus ajustes no se tocan.", "Your files, your catalog and your settings are not touched.")),
                StageFact(say("Permisos", "Permissions"),
                          say("macOS te pregunta la primera vez que nüün lea un disco o una tarjeta. Instalar no pide ninguno.",
                              "macOS asks you the first time nüün reads a disk or a card. Installing asks for none.")),
                StageFact("Internet", say("Instalar no lo usa.", "Installing does not use it."))
            ],
            doing: say("Ingreso, Flujos y Biblioteca van llegando al tablero.", "Ingest, Flows and Library are arriving on the board."),
            before: before, keep: keep)
        spec.departure = { scene, style, seconds, duration in
            AnyView(BoardExit(scene: scene, printed: style.id == poster, cue: BoardCue(seconds: seconds, duration: duration)))
        }
        return spec
    }

    /// Only the icon changes.
    private static func keep(_ style: StageStyle) {
        guard NuunAppearance.load().icon != icon(style.id) else { return }
        NuunAppearance.update { $0.icon = icon(style.id) }
    }
}
