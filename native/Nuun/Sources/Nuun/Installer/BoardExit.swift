import SwiftUI

extension EnvironmentValues {
    @Entry var boardCue: BoardCue?
}

/// Seconds into Stage's trimmed opening effect. Both takes have the same accelerating clicks and the chord at 1.50 s.
/// Only the decay stretches to fit the take. No second clock, even if a frame is missed.
struct BoardCue {
    let seconds, duration: Double
    private static let clicks = [0.0, 0.20, 0.375, 0.53, 0.66, 0.775, 0.875, 0.96, 1.035, 1.10, 1.16, 1.215, 1.27, 1.325, 1.38]
    private var hit: Double { min(1.50, duration * 0.5) }
    var struck: Bool { seconds >= hit }
    var tail: Double { min(1, max(0, (seconds - hit) / max(0.001, duration - hit))) }
    var lift: Double { Self.ease(seconds / 0.45) }

    static func ease(_ value: Double) -> Double {
        let p = min(1, max(0, value))
        return p * p * (3 - 2 * p)
    }

    /// Each click advances the sun one notch on the diagonal.
    var run: Double {
        Self.clicks.reduce(0) { $0 + 3 * Self.ease((seconds - $1) / 0.105) }
    }

    var pulse: Double {
        guard let click = Self.clicks.last(where: { $0 <= seconds }) else { return 0 }
        return sin(.pi * min(1, (seconds - click) / 0.105))
    }

    func dim(_ row: Int) -> Double { Self.ease((seconds - Self.clicks[8 + 2 * row]) / 0.09) }

    func flip(_ place: CGRect) -> Double {
        let start: Double
        if place.height == 100 {
            start = Self.clicks[min(4, max(0, Int((place.minX - 72) / 91)))]
        } else if place.height == 25 {
            start = Self.clicks[5] + (place.minX - 74) * 0.00042
        } else {
            let row = min(2, max(0, Int((place.minY - 608) / 39)))
            start = Self.clicks[8 + 2 * row] + (place.minX - 74) * 0.00018
        }
        return Self.ease((seconds - start) / (place.height > 50 ? 0.21 : 0.11))
    }
}

struct BoardExit: View {
    let scene: AnyView
    let printed: Bool
    let cue: BoardCue

    var body: some View {
        let board = scene.environment(\.boardCue, cue)
        if printed {
            board.mask { Canvas { context, size in context.fill(sheet(size), with: .color(.white)) } }
                .overlay { Canvas { context, size in poster(context, size) } }
        } else {
            board.overlay {
                Canvas { context, size in shutters(context, size, mask: false) }.blendMode(.sourceAtop)
            }
            .compositingGroup()
            .brightness(cue.struck ? 0.085 * max(0, 1 - cue.tail * 9) : 0)
            .mask { Canvas { context, size in shutters(context, size, mask: true) } }
        }
    }

    // The strokes are parallel to the original three, x − y = 308, 338, 368.
    static func rails(_ context: GraphicsContext, offset: Double, end: Double, width: Double) {
        for i in 0..<3 {
            let x = 308 + Double(i) * 30 + offset
            var rail = Path()
            rail.addLines([CGPoint(x: x - 2, y: -2), CGPoint(x: x + end, y: end)])
            context.stroke(rail, with: .color(Color(rgb: 0x141414)), lineWidth: width)
        }
    }

    /// First peel the far corner down to the tracks. The three inks then travel together across the paper.
    private var sweep: Double { BoardCue.ease((cue.tail - 0.07) / 0.93) }
    private func sheet(_ size: CGSize) -> Path {
        let corner = (size.width - 410) * (1 - BoardCue.ease(cue.tail / 0.10))
        let edge = 410 + corner - 1350 * sweep
        var sheet = Path()
        sheet.addLines([CGPoint(x: -size.height, y: 0), CGPoint(x: edge, y: 0),
                        CGPoint(x: edge + size.height, y: size.height), CGPoint(x: -size.height, y: size.height)])
        sheet.closeSubpath()
        return sheet
    }

    private func poster(_ context: GraphicsContext, _ size: CGSize) {
        guard cue.struck else { return }
        let spread = BoardCue.ease(cue.tail / 0.10), offset = -1350 * sweep
        let y = 201 + 546 * sweep, x = y + 346 + offset
        let radius = 55 + spread * 54
        let gold = Color(rgb: 0xF2A93B)
        // Paper wipes the type out of the gaps between the rails. The gold ink trails behind the black.
        func stripe(_ at: Double, _ width: Double, _ color: Color) {
            guard width > 0 else { return }
            var line = Path()
            line.addLines([CGPoint(x: at - 60, y: -60), CGPoint(x: at + size.height + 60, y: size.height + 60)])
            context.stroke(line, with: .color(color), lineWidth: width)
        }
        stripe(354 + offset, 84 * spread, Color(rgb: 0xEEEAE0))
        stripe(440 + offset + 62 * sin(.pi * sweep), 30 * spread, gold)
        context.fill(Path(ellipseIn: CGRect(x: x - radius, y: y - radius, width: radius * 2, height: radius * 2)), with: .color(gold))
        Self.rails(context, offset: offset, end: 249 + spread * size.height, width: 11 + 6 * spread)
    }

    /// Each pair of steel leaves meets at a hinge, then turns edge-on. The same geometry cuts the *whole*
    /// window, including controls, without filling the gaps around the beam or the sun.
    private func shutters(_ context: GraphicsContext, _ size: CGSize, mask: Bool) {
        let cuts = [0.0, 109, 237, 282, 385, 489, 596, 681, size.height]
        for i in 0..<(cuts.count - 1) {
            let mid = (cuts[i] + cuts[i + 1]) / 2, half = mid - cuts[i]
            let progress = (cue.tail - Double(i) * 0.069) / 0.51
            let close = BoardCue.ease(progress / 0.44)
            let open = cos(BoardCue.ease((progress - 0.44) / 0.56) * .pi / 2)
            let reach = half * open
            guard reach > 0.05 else { continue }
            if mask {
                context.fill(Path(CGRect(x: 0, y: mid - reach, width: size.width, height: 2 * reach)), with: .color(.white))
                continue
            }
            guard close > 0 else { continue }
            let depth = reach * close
            for side in [-1.0, 1.0] {
                let edge = mid + side * reach, lip = edge - side * depth
                let face = CGRect(x: 0, y: min(edge, lip), width: size.width, height: depth)
                let steel = Gradient(colors: [Color(rgb: 0x101113), Color(rgb: 0x44484B), Color(rgb: 0x232629), Color(rgb: 0x0D0E10)])
                context.fill(Path(face), with: .linearGradient(steel, startPoint: CGPoint(x: 0, y: edge), endPoint: CGPoint(x: 0, y: lip)))
                let light = Color(rgb: 0xFFB446, open * min(1, close * 4))
                context.fill(Path(CGRect(x: 0, y: lip - 0.8, width: size.width, height: 1.6)), with: .color(light))
            }
        }
    }
}
