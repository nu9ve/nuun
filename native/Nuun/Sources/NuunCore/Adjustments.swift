import Foundation
import Nu9veFormat
import Nu9veTheme
import Observation

// nüün's adjustable numbers as the suite's controls take them (nu9ve-controls-v1 §3): the one place where a limit, a
// step or a starting value becomes a `ParamSpec`. A gesture (a drag, a held arrow, a turn of the wheel, a typed figure)
// ends in one write.

/// The two sliders of a light. What moves is what the agent takes (nu9ve-lights-v1 §3): percent and mirek.
public enum LightSliders {
    /// What a light that does not say its brightness, or its white, shows.
    public static let unknownBrightness = 100.0, unknownMirek = 300

    /// `reported`: what the light has now. A light has no value of its own to go back to, so that is what a reset gives:
    /// with nothing moved it does nothing, and it never sends a level nobody chose.
    public static func brightness(reported: Double?) -> ParamSpec {
        spec("light.brightness", in: 1...100, start: reported ?? unknownBrightness, unit: "%")
    }

    /// Cold on the left, as always. Not in Kelvin, which would turn it around: an even step of mirek is already an even
    /// step for the eye.
    public static func temperature(reported: Int?) -> ParamSpec {
        spec("light.temperature", in: 153...500, start: Double(reported ?? unknownMirek), unit: "mirek")
    }

    /// The figure of a white, in Kelvin.
    public static func kelvin(mirek: Double) -> Int { 1_000_000 / max(1, Int(mirek.rounded())) }

    /// The name goes outside: it carries the light's.
    private static func spec(_ id: String, in range: ClosedRange<Double>, start: Double, unit: String) -> ParamSpec {
        ParamSpec(id: id, label: "", min: range.lowerBound, max: range.upperBound, step: 1,
                  defaultValue: min(range.upperBound, max(range.lowerBound, start)), unit: unit, largeSteps: 10)
    }
}

/// Ajustes › Apariencia › Color: hue, saturation and brightness of the base color. While one moves, every window draws
/// the color (`drawn`) and nothing is saved; the end of the gesture saves it once.
@MainActor @Observable
public final class ColorSliders {
    /// The app's: its windows read the color that is being chosen from here.
    public static let shared = ColorSliders()

    public enum Channel: CaseIterable, Sendable { case hue, saturation, brightness }

    /// The record keeps #RRGGBB; the sliders keep their own exact place, which a gray would lose. From 0 to 1.
    private var place: [Channel: Double] = [:]
    /// The color of the gesture under way.
    public private(set) var preview: ThemeColor?

    public init() { read(NuunAppearance.defaults.base) }

    /// The least brightness offered.
    public static let minimumBrightness = 0.15

    public static func spec(_ channel: Channel) -> ParamSpec {
        let start = (places(NuunAppearance.defaults.base)[channel] ?? 0) * scale(channel)
        return switch channel {
        case .hue: ParamSpec(id: "color.hue", label: "Matiz (H)", min: 0, max: 360, step: 1, defaultValue: start, unit: "°")
        case .saturation: ParamSpec(id: "color.saturation", label: "Saturación (S)", min: 0, max: 100, step: 1, defaultValue: start, unit: "%")
        case .brightness: ParamSpec(id: "color.brightness", label: "Brillo (V)", min: minimumBrightness * 100, max: 100, step: 1, defaultValue: start, unit: "%")
        }
    }

    /// Takes the places of a color that did not come from the sliders: the saved one, a preset.
    public func read(_ color: ThemeColor) { place = Self.places(color) }

    /// A channel in the units of its figure.
    public func shown(_ channel: Channel) -> Double { (place[channel] ?? 0) * Self.scale(channel) }

    public func move(_ channel: Channel, to shown: Double) {
        place[channel] = shown / Self.scale(channel)
        preview = .hsv(place[.hue] ?? 0, place[.saturation] ?? 0, place[.brightness] ?? 1)
    }

    /// What the controls say when a gesture starts and ends.
    public func editing(_ now: Bool, save: (ThemeColor) -> Void) {
        guard !now, let color = preview else { return }
        save(color)
        preview = nil
    }

    /// The record as the windows draw it.
    public func drawn(_ record: AppearanceRecord) -> AppearanceRecord {
        guard let preview else { return record }
        var record = record
        // As it will read once saved.
        record.base = ThemeColor(hex: preview.hex) ?? preview
        return record
    }

    private static func scale(_ channel: Channel) -> Double { channel == .hue ? 360 : 100 }
    private static func places(_ color: ThemeColor) -> [Channel: Double] {
        let hsv = color.hsv
        return [.hue: hsv.hue, .saturation: hsv.saturation, .brightness: max(minimumBrightness, hsv.value)]
    }
}
