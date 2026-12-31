import AppKit
import AVFoundation
import Nu9veStage
import Nu9veTheme
import SwiftUI
import Testing
@testable import Nuun

/// The self-installer (Installer/NuunInstaller.swift) with the art of the Windows Setup. The copy itself is proven in the core.
@MainActor struct InstallerTests {
    static let package = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
    static let art = package.deletingLastPathComponent().appendingPathComponent("windows/Nuun.Setup/Assets")
    private let demo = SelfInstall(app: "nüün", file: "nuun", source: URL(fileURLWithPath: "/nowhere/nuun.app"), folder: URL(fileURLWithPath: "/Applications"), demo: true)

    @Test func bothStylesHaveTheirArtAndMusic() throws {
        let spec = NuunInstaller.spec(Self.art)
        #expect(spec.styles.map(\.id) == [NuunInstaller.modern, NuunInstaller.poster])
        for style in spec.styles {
            #expect(style.scene() != nil, "\(style.id)")
            let track = try #require(style.track)
            for file in [track.calm, track.full, track.effects] {
                let audio = try AVAudioFile(forReading: file)
                #expect(audio.processingFormat.sampleRate == 44_100)
                let least = file == track.effects ? track.slot * Double(track.names.count - 1) : track.intro + track.loop + 0.3
                #expect(Double(audio.length) / 44_100 >= least, "\(file.lastPathComponent) of \(style.id)")
            }
        }
    }

    /// It opens with the look the person already has.
    @Test func itStartsWithTheIconThatIsChosen() {
        #expect(NuunInstaller.spec(Self.art).first == NuunInstaller.modern)
        for style in [NuunInstaller.modern, NuunInstaller.poster] {
            #expect(NuunInstaller.spec(Self.art, first: NuunInstaller.icon(style)).first == style)
        }
    }

    @Test func switchingLanguageKeepsTheBoardAndTranslatesTheWait() throws {
        let es = NuunInstaller.spec(Self.art, first: .original, language: .es, before: NuunInstaller.open)
        let picker = try #require(es.languagePicker)
        let area = CGRect(x: picker.at.x - 48, y: picker.at.y - 15, width: 96, height: 30)
        #expect(area.minX > 466 && area.maxX < 612 && area.maxY < BoardScene.page.minY)
        #expect(!BoardScene.pads.contains(where: { $0.intersects(area) }))
        let en = picker.translate(.en)
        #expect(en.styles.map(\.id) == es.styles.map(\.id))
        #expect(en.first == NuunInstaller.poster)
        #expect(en.before?()?.title == "nüün is open")
        #expect(en.styles.last?.open == "Open nüün")
        #expect(en.styles.last?.label == "Poster")
        let back = picker.translate(.es)
        #expect(back.before?()?.title == "nüün está abierto")
        #expect(back.styles.last?.open == "Abrir nüün")
    }

    @Test func theBoardHasRoomForItsWords() {
        for language in StageLanguage.allCases { #expect(BoardScene.Words(language).fits, "\(language)") }
        #expect(NuunInstaller.spec(Self.art, language: .en).language == .en)
    }

    /// `NUUN_INSTALLER_PICTURES=<folder>` leaves every page there, to look at them.
    @Test func everyPageIsDrawn() throws {
        let to = ProcessInfo.processInfo.environment["NUUN_INSTALLER_PICTURES"].map { URL(fileURLWithPath: $0, isDirectory: true) }
        for (look, icon, language) in [("moderno", AppIconStyle.bender, StageLanguage.es), ("cartel", .original, .es), ("moderno-en", .bender, .en), ("cartel-en", .original, .en)] {
            for (name, still) in [("inicio", StageInstaller.Still.welcome), ("arrastrar", .drag), ("instalando", .installing(0.6)), ("listo", .done), ("error", .failed(language("No hay espacio suficiente en el disco.", "There is not enough space on the disk.")))] {
                let picture = try #require(StageInstaller.picture(demo, NuunInstaller.spec(Self.art, first: icon, language: language), still))
                #expect(picture.width == 1520 && picture.height == 1540)
                guard let to else { continue }
                try #require(NSBitmapImageRep(cgImage: picture).representation(using: .png, properties: [:])).write(to: to.appendingPathComponent("\(look)-\(name).png"))
            }
        }
    }

    /// `NUUN_WRITE_WINDOW=1` draws again what a person sees when the disk opens (native/Nuun/packaging/window).
    @Test func writesTheWindowPicture() throws {
        guard ProcessInfo.processInfo.environment["NUUN_WRITE_WINDOW"] != nil else { return }
        let renderer = ImageRenderer(content: DiskWindow(deck: try #require(BoardScene.Deck(Self.art.appendingPathComponent(NuunInstaller.modern)))))
        renderer.scale = 2
        renderer.isOpaque = true
        let image = NSBitmapImageRep(cgImage: try #require(renderer.cgImage))
        try #require(image.representation(using: .png, properties: [:])).write(to: Self.package.appendingPathComponent("packaging/window/window@2x.png"))
    }
}

/// Only the app, on its plate, under the board that says what to do: a double click opens the installer.
private struct DiskWindow: View {
    let deck: BoardScene.Deck
    private func color(_ hex: UInt32, _ opacity: Double = 1) -> Color {
        Color(.sRGB, red: Double(hex >> 16 & 0xFF) / 255, green: Double(hex >> 8 & 0xFF) / 255, blue: Double(hex & 0xFF) / 255, opacity: opacity)
    }
    var body: some View {
        Canvas { context, size in
            context.fill(Path(CGRect(origin: .zero, size: size)), with: .linearGradient(Gradient(colors: [color(0x4A4E52), color(0x26282B)]), startPoint: .zero, endPoint: CGPoint(x: 0, y: 440)))
            context.fill(Path(CGRect(origin: .zero, size: size)), with: .radialGradient(Gradient(colors: [color(0xFFB23E, 0.4), .clear]), center: CGPoint(x: 360, y: 214), startRadius: 60, endRadius: 330))
            board("nüün", .big, 0.76, at: 16, context)
            // The plate: a flat tone where Finder's black or white name is read (nu9ve_dmg.py --check).
            let plate = Path(roundedRect: CGRect(x: 248, y: 124, width: 224, height: 188), cornerRadius: 9)
            context.drawLayer { $0.addFilter(.blur(radius: 10)); $0.fill(plate.offsetBy(dx: 0, dy: 6), with: .color(.black.opacity(0.7))) }
            context.fill(plate, with: .color(color(0x74787B)))
            context.stroke(plate, with: .color(color(0xA9AEB2)), lineWidth: 1.5)
            // One picture for everyone, so it says it in both languages.
            board("DOBLE CLIC PARA INSTALAR", .line, 1.0, at: 328, context)
            board("DOUBLE CLICK TO INSTALL", .line, 0.8, at: 382, context)
        }
        .frame(width: 720, height: 440)
    }

    /// A line of the board, centered, in its dark box.
    private func board(_ text: String, _ size: BoardScene.Size, _ scale: Double, at y: Double, _ context: GraphicsContext) {
        let one = (size.width + size.gap) * scale, wide = one * Double(text.count) - size.gap * scale, x = (720 - wide) / 2, pad = 9.0
        let box = Path(roundedRect: CGRect(x: x - pad, y: y, width: wide + pad * 2, height: size.height * scale + pad * 2), cornerRadius: 7)
        context.fill(box, with: .color(color(0x0B0C0D)))
        context.stroke(box, with: .color(color(0x7A7F84, 0.8)), lineWidth: 1)
        for (i, letter) in text.enumerated() {
            let place = CGRect(x: x + Double(i) * one, y: y + pad, width: size.width * scale, height: size.height * scale)
            let flap = BoardScene.Flap(place, size, letter, false)
            flap.now = letter
            deck.draw(flap, in: context, shade: 1)
            context.fill(Path(CGRect(x: place.minX, y: place.midY - 0.5, width: place.width, height: 1)), with: .color(.black.opacity(0.8)))
        }
    }
}
