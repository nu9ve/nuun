import AppKit
import Nu9veControls
import Nu9veFormat
import Nu9veLights
import Nu9vePeriod
import Nu9veSoundUI
import Nu9veTheme
import SwiftUI
import Testing
@testable import Nuun
@testable import NuunCore

/// nüün's numbers on the suite's controls (nu9ve-controls-v1 §3): limits, steps and where each one starts.
@MainActor struct AdjustmentSpecTests {
    @Test func lightsKeepTheirLimits() {
        let level = LightSliders.brightness(reported: 43), white = LightSliders.temperature(reported: 366)
        #expect(level.isValid && level.min == 1 && level.max == 100 && level.step == 1 && level.defaultValue == 43)
        #expect(white.isValid && white.min == 153 && white.max == 500 && white.step == 1 && white.defaultValue == 366)
        // What a light that says nothing shows, as before.
        #expect(LightSliders.brightness(reported: nil).defaultValue == 100 && LightSliders.temperature(reported: nil).defaultValue == 300)
        // A light outside the limits does not break its slider.
        #expect(LightSliders.brightness(reported: 0).isValid && LightSliders.temperature(reported: 600).isValid)
        #expect(level.stepped(43) == 44 && level.stepped(43, .large) == 53 && level.stepped(100) == 100)
        #expect(LightSliders.kelvin(mirek: 153) == 6535 && LightSliders.kelvin(mirek: 500) == 2000)
    }

    @Test func colorKeepsItsLimitsAndStartsAtNuuns() {
        let hue = ColorSliders.spec(.hue), saturation = ColorSliders.spec(.saturation), brightness = ColorSliders.spec(.brightness)
        for spec in [hue, saturation, brightness] { #expect(spec.isValid && spec.step == 1, "\(spec.label)") }
        #expect(hue.min == 0 && hue.max == 360 && saturation.min == 0 && saturation.max == 100)
        #expect(brightness.min == 15 && brightness.max == 100 && brightness.defaultValue == 100)
        // A reset of the three is nüün's color, to the last digit of its hex.
        let color = ColorSliders()
        color.read(ThemeColor(hex: "#3366CC")!)
        var saved: [ThemeColor] = []
        for channel in ColorSliders.Channel.allCases {
            color.move(channel, to: ColorSliders.spec(channel).defaultValue)
            color.editing(false) { saved.append($0) }
        }
        #expect(saved.count == 3 && saved.last?.hex == "#FFBB5C")
    }
}

/// One gesture is one write, whatever made it: the core's own handling over nüün's color.
@MainActor struct ColorGestureTests {
    @MainActor private final class Page {
        let color = ColorSliders(), gesture = ParamGesture()
        var record = NuunAppearance.defaults, saves = 0
        init() { color.read(record.base) }
        func act(_ channel: ColorSliders.Channel, _ action: (ParamGesture) -> Void) {
            func update() {
                gesture.update(ColorSliders.spec(channel), value: color.shown(channel), write: { self.color.move(channel, to: $0) },
                               editing: { self.color.editing($0) { self.record.base = $0; self.saves += 1 } })
            }
            update(); action(gesture); update()
        }
    }

    @Test func aDragDrawsAsItMovesAndSavesOnce() {
        let page = Page()
        page.act(.hue) { $0.grab() }
        var drawn = Set<String>()
        for _ in 0..<10 { page.act(.hue) { $0.drag(by: 0.05, fine: false) }; drawn.insert(page.color.drawn(page.record).base.hex) }
        #expect(page.saves == 0 && page.record == NuunAppearance.defaults && drawn.count == 10)
        let last = page.color.drawn(page.record).base.hex
        page.act(.hue) { $0.finish() }
        #expect(page.saves == 1 && page.record.base.hex == last && page.color.preview == nil)
        #expect(page.color.drawn(page.record) == page.record)
    }

    @Test func aHeldArrowATypedFigureAndAClickAreOneEach() {
        let page = Page()
        for _ in 0..<6 { page.act(.brightness) { $0.step(.normal, count: -1) } }
        #expect(page.saves == 0)
        page.act(.brightness) { $0.finish() }
        #expect(page.saves == 1 && page.color.shown(.brightness) == 94)
        page.act(.saturation) { $0.set(20) }
        page.act(.hue) { $0.jump(to: 0.5) }
        #expect(page.saves == 3 && page.color.shown(.hue) == 180)
        // Nothing moved, nothing saved.
        page.act(.hue) { $0.finish() }
        page.act(.hue) { $0.step(.normal, count: 0) }
        #expect(page.saves == 3)
    }

    @Test func aGrayKeepsTheHueOfItsSlider() {
        let page = Page()
        page.act(.hue) { $0.set(200) }
        page.act(.saturation) { $0.set(0) }
        #expect(page.color.shown(.hue) == 200)
        page.act(.saturation) { $0.set(100) }
        #expect(abs(page.record.base.hsv.hue * 360 - 200) < 1)
    }
}

/// The real rows in a window that is never on screen, with a fake agent. A synthesized mouse does not reach SwiftUI's
/// gestures from here: dragging and the wheel are tried by hand.
@MainActor @Suite(.serialized) struct SliderWindowTests {
    private final class Desk: NSWindow {
        override var canBecomeKey: Bool { true }
        override var isKeyWindow: Bool { true }
        func key(_ code: UInt16, _ characters: String, _ type: NSEvent.EventType = .keyDown) {
            sendEvent(NSEvent.keyEvent(with: type, location: .zero, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                       windowNumber: windowNumber, context: nil, characters: characters,
                                       charactersIgnoringModifiers: characters, isARepeat: false, keyCode: code)!)
        }
        func mouse(_ type: NSEvent.EventType, _ point: NSPoint) {
            NSApp.sendEvent(NSEvent.mouseEvent(with: type, location: point, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime,
                                               windowNumber: windowNumber, context: nil, eventNumber: 0, clickCount: 1, pressure: 1)!)
        }
    }

    /// A note half written, as in Inicio, and the view under it.
    private struct Page<Rows: View>: View {
        @State var note = "una nota a medias"
        let rows: Rows
        var body: some View {
            VStack(spacing: 10) {
                TextField("Nota", text: $note)
                rows
                Spacer()
            }
        }
    }

    private func desk(_ view: some View) async throws -> (Desk, NSTextField) {
        let window = Desk(contentRect: NSRect(x: -4000, y: -4000, width: 600, height: 200), styleMask: [.borderless], backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false
        let host = NSHostingView(rootView: Page(rows: view))
        window.contentView = host
        window.orderBack(nil)
        try await settle()
        window.recalculateKeyViewLoop()
        return (window, try #require(Self.fields(host).first))
    }
    private static func fields(_ view: NSView) -> [NSTextField] {
        ((view as? NSTextField).map { $0.isEditable ? [$0] : [] } ?? []) + view.subviews.flatMap(fields)
    }
    /// Where the slider is: behind it, and it takes nothing.
    private struct Place: NSViewRepresentable {
        final class Mark: NSView { override func hitTest(_ point: NSPoint) -> NSView? { nil } }
        func makeNSView(context: Context) -> Mark { Mark() }
        func updateNSView(_ view: Mark, context: Context) {}
    }
    private static func place(_ view: NSView) -> NSView? {
        view is Place.Mark ? view : view.subviews.lazy.compactMap(place).first
    }
    private func settle() async throws { try await Task.sleep(for: .milliseconds(100)) }
    private func eventually(_ condition: () -> Bool) async throws {
        for _ in 0..<60 where !condition() { try await Task.sleep(for: .milliseconds(50)) }
    }

    private func light(_ store: HomeLightsStore, _ capabilities: [String], brightness: Double? = 80, mirek: Int? = 366) -> some View {
        LightControlRow(store: store, target: "hue:techo", title: "Techo", on: true, brightness: brightness, preview: nil,
                        reachable: true, writable: true, capabilities: capabilities, mirek: mirek)
    }

    @Test(arguments: ["brightness", "temperature"]) func aHeldArrowOnALightSendsOneOrder(_ control: String) async throws {
        let agent = try FakeLightsAgent { method, _ in
            method == "lights_set" ? ["data": ["transition_ms": 300, "queued": ["hue:techo"], "unreachable": [], "skipped": [], "look": NSNull(), "scene": NSNull()]]
                : ["error": ["code": "not_found", "message": ""]]
        }
        defer { agent.stop() }
        let store = HomeLightsStore(client: LightsClient(engines: agent.engines))
        let (window, note) = try await desk(light(store, [control]))
        defer { window.close() }
        window.selectKeyView(following: note)
        try await settle()
        for _ in 0..<5 { window.key(124, "\u{F703}"); try await settle() }
        #expect(agent.params(of: "lights_set").isEmpty, "nothing is sent while it moves")
        window.key(124, "\u{F703}", .keyUp)
        try await eventually { !agent.params(of: "lights_set").isEmpty }
        try await settle()
        let sent = agent.params(of: "lights_set").compactMap { $0["state"] as? [String: Any] }
        #expect(sent.count == 1)
        if control == "brightness" { #expect(sent.first?["brightness"] as? Double == 85 && sent.first?["on"] as? Bool == true) }
        else { #expect(sent.first?["mirek"] as? Int == 371 && sent.first?["on"] == nil) }
        // Keys that are not the slider's send nothing.
        window.key(49, " "); window.key(49, " ", .keyUp)
        try await settle()
        #expect(agent.params(of: "lights_set").count == 1)
    }

    /// The core's slider does it alone: a second one in nüün took the keyboard from the note again.
    @Test func aSliderUsedWithTheMouseGivesTheKeyboardBack() async throws {
        let (window, note) = try await desk(Nu9veSlider(value: .constant(50), spec: LightSliders.brightness(reported: 50)).background(Place()))
        defer { window.close() }
        window.makeFirstResponder(note)
        try await settle()
        note.currentEditor()?.selectedRange = NSRange(location: 4, length: 0)
        let slider = try #require(window.contentView.flatMap(Self.place))
        let center = slider.convert(NSPoint(x: slider.bounds.midX, y: slider.bounds.midY), to: nil)
        window.mouse(.leftMouseDown, center)
        // What the press does in a window on screen: the slider takes the keyboard.
        window.selectKeyView(following: note)
        try await settle()
        #expect(note.currentEditor() == nil)
        window.mouse(.leftMouseUp, center)
        try await settle()
        let editor = try #require(note.currentEditor())
        #expect(window.firstResponder === editor)
        #expect(editor.selectedRange == NSRange(location: 4, length: 0), "the note goes on where it was")
    }

    @Test func aSliderReachedWithTabKeepsTheArrows() async throws {
        let (window, note) = try await desk(Nu9veSlider(value: .constant(50), spec: LightSliders.brightness(reported: 50)).background(Place()))
        defer { window.close() }
        window.selectKeyView(following: note)
        try await settle()
        let holder = window.firstResponder
        let slider = try #require(window.contentView.flatMap(Self.place))
        let center = slider.convert(NSPoint(x: slider.bounds.midX, y: slider.bounds.midY), to: nil)
        window.mouse(.leftMouseDown, center)
        window.mouse(.leftMouseUp, center)
        try await settle()
        #expect(note.currentEditor() == nil && window.firstResponder === holder)
    }

    /// The narrowest Ajustes: 620 less its list and margins.
    private static let settingsWidth: CGFloat = 380

    @Test func theVolumesAreWholeInEverySkin() async throws {
        let sounds = AppSounds(source: .appearance(load: { NuunAppearance.defaults }, save: { _ in }))
        for skin in ThemeSkin.allCases {
            let rows = VStack(alignment: .leading, spacing: 12) { SoundSettingsRows(sounds: sounds, appName: "nüün") }
            try await fits(rows, skin, figures: 4)
        }
    }

    @Test func theColorRowsAreWholeInEverySkin() async throws {
        for skin in ThemeSkin.allCases { try await fits(Grid(alignment: .leading) { ColorRows { _ in } }, skin, figures: 3) }
    }

    private func fits(_ rows: some View, _ skin: ThemeSkin, figures: Int) async throws {
        let palette = CreatorPalette(skin: skin, dark: skin.forcedDark(era: .tinted) ?? false, base: NuunAppearance.defaults.base, era: .tinted)
        let host = NSHostingView(rootView: rows.fontDesign(skin == .terminal ? .monospaced : nil)
            .buttonStyle(Nu9veButtonStyle()).textFieldStyle(Nu9veTextFieldStyle())
            .environment(\.creatorPalette, palette)
            .environment(\.skinControls, SkinControlColors(skin: skin, roles: palette.roles)))
        host.frame = NSRect(x: 0, y: 0, width: Self.settingsWidth, height: 500)
        host.layoutSubtreeIfNeeded()
        try await settle()
        let found = Self.fields(host)
        #expect(found.count == figures, "\(skin)")
        for field in found {
            let frame = field.convert(field.bounds, to: host)
            #expect(host.bounds.contains(frame), "\(skin) \(field.stringValue) \(frame)")
            let font = try #require(field.font)
            // The longest it can say, not only what it says now.
            let text = ("100%" as NSString).size(withAttributes: [.font: font]).width
            #expect(frame.width >= text, "\(skin) \(text) in \(frame.width)")
        }
    }
}
