import ImageIO
import Nu9veStage
import SwiftUI

/// The platform board of the Windows Setup (native/windows/Nuun.Setup/BoardScene.cs), of letters that flip, with the same
/// layers, places and times. nüün's three sections go from «En andén» to «Listo» with the real percentage; at the end the
/// whole board flips at once and the sun comes out. In the poster the sun rolls down the rails as the install advances.
@MainActor final class BoardScene {
    static let size = CGSize(width: 760, height: 770)
    static let page = CGRect(x: 106, y: 296, width: 548, height: 282)
    /// On the plate over the board, as in Windows.
    static let buttons = CGPoint(x: 652, y: 83)
    /// Between the destination and the percentage on the same strip.
    static let languages = CGPoint(x: 540, y: 258.5)

    /// Stage retains a painter per style. Each reads this selection when it next paints.
    @MainActor final class Selection {
        var language: StageLanguage
        init(_ language: StageLanguage) { self.language = language }
    }
    /// The name and the platform, with the gaps between their letters: what a hand can press.
    private static let name = CGRect(x: 72, y: 128, width: 357, height: 100), nine = CGRect(x: 604, y: 128, width: 84, height: 100)
    static let pads = [name, nine]

    /// The order of the cards in paletas.png: a row of big ones and, for each color, the ones of a line and of a row.
    private static let letters = Array(" ABCDEÉFGHIJKLMNOPQRSTUVWXYZ0123456789%"), bigLetters = Array("nü9* fotciedrvz")
    /// The 9 with the sun behind it.
    private static let sunny: Character = "*"
    private static let title = Array("nüün")
    /// What the name turns into under a hand, with the letters of paletas.png: what nüün takes care of.
    private static let words = ["foto", "cine", "dron", "voz "].map(Array.init)
    /// What the board says in each language, within its flaps: 12 and 6 over the page, 10 and 9 in each row.
    @MainActor struct Words {
        let from: String, to: String, rows: [String], states: [String]
        init(_ say: StageLanguage) {
            (from, to) = (say("ESTE ARCHIVO", "THIS FILE"), say("TU MAC", "MY MAC"))
            rows = [say("INGRESO", "INGEST"), say("FLUJOS", "FLOWS"), say("BIBLIOTECA", "LIBRARY")]
            states = [say("EN ANDÉN", "WAITING"), say("EN CAMINO", "EN ROUTE"), say("LISTO", "READY")]
        }
        var fits: Bool {
            from.count <= 12 && to.count <= 6 && rows.allSatisfy { $0.count <= 10 } && states.allSatisfy { $0.count <= 9 }
                && (rows + states + [from, to]).joined().allSatisfy { BoardScene.letters.contains($0) }
        }
    }
    private var states: [String]
    private var origin: [Flap] = [], destination: [Flap] = []

    enum Size: CaseIterable {
        case big, line, row
        var width: Double { switch self { case .big: 84; case .line: 17; case .row: 19 } }
        var height: Double { switch self { case .big: 100; case .line: 25; case .row: 30 } }
        var gap: Double { switch self { case .big: 7; case .line: 2.4; case .row: 2.6 } }
    }

    @MainActor final class Flap {
        let place: CGRect, size: Size
        var now: Character = " ", goal: Character, next: Character?, accent: Bool, turn = 0.0, wait = 0.0, left = 0
        init(_ place: CGRect, _ size: Size, _ goal: Character, _ accent: Bool) { (self.place, self.size, self.goal, self.accent) = (place, size, goal, accent) }
        func spin(_ goal: Character, after wait: Double, _ turns: Int) { (self.goal, self.wait, left) = (goal, wait, turns) }
    }

    private struct Card { let whole, top, bottom: Image }
    /// The cards of paletas.png, cut once.
    @MainActor struct Deck {
        private var cards: [Size: [Bool: [Character: Card]]] = [:]

        init?(_ folder: URL) {
            guard let strip = Self.read(folder.appendingPathComponent("paletas.png")) else { return nil }
            func cut(_ order: [Character], _ size: Size, step: Double, top: Double) -> [Character: Card]? {
                var row: [Character: Card] = [:]
                for (i, letter) in order.enumerated() {
                    let place = CGRect(x: Double(i) * step * 2, y: top * 2, width: size.width * 2, height: size.height * 2), half = size.height
                    guard let whole = strip.cropping(to: place),
                          let upper = strip.cropping(to: CGRect(x: place.minX, y: place.minY, width: place.width, height: half)),
                          let lower = strip.cropping(to: CGRect(x: place.minX, y: place.minY + half, width: place.width, height: half)) else { return nil }
                    row[letter] = Card(whole: Image(decorative: whole, scale: 2), top: Image(decorative: upper, scale: 2), bottom: Image(decorative: lower, scale: 2))
                }
                return row
            }
            guard let big = cut(BoardScene.bigLetters, .big, step: 85, top: 0),
                  let line = cut(BoardScene.letters, .line, step: 20, top: 100), let lineAccent = cut(BoardScene.letters, .line, step: 20, top: 157),
                  let row = cut(BoardScene.letters, .row, step: 20, top: 126), let rowAccent = cut(BoardScene.letters, .row, step: 20, top: 183) else { return nil }
            // The big ones already have their color.
            cards = [.big: [false: big, true: big], .line: [false: line, true: lineAccent], .row: [false: row, true: rowAccent]]
        }

        private func card(_ letter: Character, _ flap: Flap) -> Card? { cards[flap.size]?[flap.accent].flatMap { $0[letter] ?? $0[" "] } }

        /// A letter that is still, or one that falls: behind, the next one's top and the last one's bottom; in front, the leaf.
        func draw(_ flap: Flap, in context: GraphicsContext, shade dark: Double, closing: Double = 0) {
            guard let now = card(flap.now, flap) else { return }
            let place = flap.place
            // Leaving turns the same leaves to their blank side, without changing the board if opening fails.
            let target: Character? = closing > 0 ? " " : flap.next
            guard let letter = target, let next = card(letter, flap) else { return context.draw(now.whole, in: place) }
            func half(_ image: Image, top: Bool, open: Double, shade: Double) {
                let high = place.height / 2 * open
                guard high > 0.05 else { return }
                let part = CGRect(x: place.minX, y: top ? place.midY - high : place.midY, width: place.width, height: high)
                context.draw(image, in: part)
                if shade > 0.01 { context.fill(Path(part), with: .color(.black.opacity(shade))) }
            }
            let p = closing > 0 ? closing : min(1, max(0, flap.turn))
            half(next.top, top: true, open: 1, shade: 0.35 * (1 - p) * dark)
            half(now.bottom, top: false, open: 1, shade: p > 0.5 ? 0.6 * (p - 0.5) * dark : 0)
            if p < 0.5 { half(now.top, top: true, open: cos(p * .pi), shade: p * dark) }
            else { half(next.bottom, top: false, open: -cos(p * .pi), shade: (1 - p) * 0.9 * dark) }
        }

        /// Decoded here, once: a crop of a file would read it again.
        static func read(_ file: URL) -> CGImage? {
            guard let source = CGImageSourceCreateWithURL(file as CFURL, nil), let image = CGImageSourceCreateImageAtIndex(source, 0, nil),
                  let space = CGColorSpace(name: CGColorSpace.sRGB),
                  let context = CGContext(data: nil, width: image.width, height: image.height, bitsPerComponent: 8, bytesPerRow: 0, space: space,
                                          bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
            context.draw(image, in: CGRect(x: 0, y: 0, width: image.width, height: image.height))
            return context.makeImage()
        }
    }

    private struct Row { let label: [Flap], state: [Flap], lamp: Double; var stage = 0 }

    private let deck: Deck, beam: CGImage?, board, seams: CGImage, printed: Bool
    /// The board's frame around the fifth letter of «TU PC», used again for the sixth of «TU MAC».
    private let sixth: (board: CGImage, seams: CGImage)?
    private static let fifth = CGRect(x: 350 + 4 * 19.4 - 1, y: 238, width: 19.4, height: 40)
    private var flaps: [Flap] = [], name: [Flap] = [], platform: Flap, percent: [Flap] = [], rows: [Row] = []
    private var under: Flap?, word = 0, away = 0.0, quiet = 0.0, idle = 0.0, step = StageStep.welcome, since = 9.0, shown = 0

    /// `printed`: the poster, in flat inks; without it, the steel board.
    static func painter(_ folder: URL, printed: Bool, selection: Selection) -> StagePainter? {
        guard let deck = Deck(folder), let board = StageArt.layer(folder, "tablero"), let seams = Deck.read(folder.appendingPathComponent("junta.png")) else { return nil }
        let beam = printed ? nil : StageArt.layer(folder, "viga")
        guard printed || beam != nil else { return nil }
        var shownLanguage = selection.language
        let scene = BoardScene(deck, beam: beam, board: board, seams: seams, printed: printed, Words(shownLanguage))
        return { frame in
            if shownLanguage != selection.language {
                shownLanguage = selection.language
                scene.translate(Words(shownLanguage))
            }
            return AnyView(scene.view(frame))
        }
    }

    private init(_ deck: Deck, beam: CGImage?, board: CGImage, seams: CGImage, printed: Bool, _ words: Words) {
        (self.deck, self.beam, self.board, self.seams, self.printed) = (deck, beam, board, seams, printed)
        states = words.states
        let piece = Self.fifth.applying(CGAffineTransform(scaleX: 2, y: 2)).integral
        sixth = board.cropping(to: piece).flatMap { under in seams.cropping(to: piece).map { (under, $0) } }
        platform = Flap(Self.nine, .big, "9", true)
        name = strip("nüün", 4, 72, 128, .big)
        flaps.append(platform)
        origin = strip(words.from, 12, 74, 246, .line)
        destination = strip(words.to, 6, 350, 246, .line)
        percent = strip("  0%", 4, 612.8, 246, .line, accent: true)
        rows = words.rows.enumerated().map { i, name in
            let y = 608 + Double(i) * 39
            _ = strip("\(i + 1)", 1, 74, y, .row, accent: true)
            let label = strip(name, 10, 110, y, .row)
            return Row(label: label, state: strip(words.states[0], 9, 494.2, y, .row), lamp: y + 15)
        }
        // It opens empty and the letters arrive with the music.
        for flap in flaps { (flap.left, flap.wait) = (.random(in: 3...6), (flap.place.minX - 40) / 680 * 1.1 + .random(in: 0...0.4)) }
    }

    private func strip(_ text: String, _ count: Int, _ x: Double, _ y: Double, _ size: Size, accent: Bool = false) -> [Flap] {
        let text = Array(text)
        let made = (0..<count).map { i in
            Flap(CGRect(x: x + Double(i) * (size.width + size.gap), y: y, width: size.width, height: size.height), size, i < text.count ? text[i] : " ", accent)
        }
        flaps += made
        return made
    }

    // MARK: - What the board says

    private func write(_ strip: [Flap], _ text: String) {
        let text = Array(text), figures = strip.first === percent.first
        for (i, flap) in strip.enumerated() {
            let letter = i < text.count ? text[i] : " "
            if flap.goal != letter { flap.spin(letter, after: Double(i) * 0.035, figures ? 0 : .random(in: 2...5)) }
        }
    }

    /// Retarget only the words, leaving the hand, sun and percentage alone.
    private func translate(_ words: Words) {
        write(origin, words.from)
        write(destination, words.to)
        states = words.states
        for (index, row) in rows.enumerated() {
            write(row.label, words.rows[index])
            write(row.state, states[row.stage])
        }
    }

    /// The percentage and where each section is.
    private func tell(_ frame: StageFrame) {
        let part = switch frame.step { case .done: 1.0; case .installing: min(1, max(0, frame.progress)); case .welcome: 0.0 }
        let now = Int((part * 100).rounded())
        // By fives, so there is time to read it, and straight to the number: one in between would be a false percentage.
        if now != shown, now == 0 || now == 100 || abs(now - shown) >= 5 {
            shown = now
            write(percent, String(repeating: " ", count: 3 - "\(now)".count) + "\(now)%")
        }
        for i in rows.indices {
            let stage = frame.step == .welcome ? 0 : part >= Double(i + 1) / 3 - 1e-6 ? 2 : part >= Double(i) / 3 ? 1 : 0
            guard stage != rows[i].stage else { continue }
            rows[i].stage = stage
            for flap in rows[i].state { flap.accent = stage == 2 }
            write(rows[i].state, states[stage])
        }
    }

    // MARK: - Under a hand

    /// The board plays with the mouse: a letter it touches turns; the ones of the name look for another word, a press writes
    /// it whole, and when the mouse leaves they come back to nüün. The percentage never turns: it would say a false number.
    private func play(_ frame: StageFrame) {
        // The end is the board's: nobody touches it until the letters land.
        if step == .done, since < 2.4 { return }
        quiet -= frame.delta
        func over(_ place: CGRect, _ at: CGPoint?) -> Bool { at.map(place.contains) ?? false }
        func next() { if zip(name, Self.words[word]).allSatisfy({ $0.goal == $1 }) { word = (word + 1) % Self.words.count } }

        let now = frame.pointer.flatMap { at in flaps.first { $0.place.contains(at) } }
        if let now, now !== under, !percent.contains(where: { $0 === now }) {
            if let i = name.firstIndex(where: { $0 === now }) { next(); now.spin(Self.words[word][i], after: 0, .random(in: 3...5)) }
            else if now.next == nil, now.left <= 0, now.now != " " || now.size == .big { now.left = 3 }
            if quiet <= 0, now.size == .big || now.now != " " { frame.sound("hover", gain: now.size == .big ? 0.7 : 0.3); quiet = 0.07 }
        }
        under = now

        if over(Self.name, frame.press) {
            next()
            for (i, flap) in name.enumerated() { flap.spin(Self.words[word][i], after: Double(i) * 0.06, .random(in: 3...5)) }
            frame.sound("select")
        }
        if step != .done {
            if over(Self.nine, frame.press), platform.goal != Self.sunny { platform.spin(Self.sunny, after: 0, 3); frame.sound("select") }
            else if platform.goal == Self.sunny, !over(Self.nine, frame.pointer) { platform.spin("9", after: 0.3, 2) }
        }
        away = over(Self.name, frame.pointer) ? 0 : away + frame.delta
        guard away > 0.6, zip(name, Self.title).contains(where: { $0.goal != $1 }) else { return }
        // The name again; the next time it looks for another word.
        word = (word + 1) % Self.words.count
        for (i, flap) in name.enumerated() { flap.spin(Self.title[i], after: Double(i) * 0.07, .random(in: 3...5)) }
    }

    // MARK: - What moves

    private func advance(_ frame: StageFrame) {
        if frame.step != step {
            (step, since) = (frame.step, 0)
            for (i, flap) in name.enumerated() { flap.goal = Self.title[i] }
            if step == .done { for flap in flaps { (flap.left, flap.wait) = (.random(in: 7...9), (flap.place.minX - 40) / 680 * 0.45) } }
            platform.goal = step == .done ? Self.sunny : "9"
        }
        since += frame.delta
        tell(frame)
        guard frame.moves else {
            since = 9
            for flap in flaps { (flap.now, flap.next, flap.left, flap.wait) = (flap.goal, nil, 0, 0) }
            return
        }
        play(frame)
        // At rest a letter turns now and then; the more it advances, the more they do.
        idle -= frame.delta * (0.25 + 5 * frame.drive)
        if idle <= 0, step != .done, let flap = flaps.randomElement() {
            idle = .random(in: 1...2)
            if flap.size != .big, flap.next == nil, flap.left <= 0, flap.now != " ", !percent.contains(where: { $0 === flap }) { flap.left = 3 }
        }
        for flap in flaps { turn(flap, frame.delta) }
    }

    private func turn(_ flap: Flap, _ seconds: Double) {
        if flap.wait > 0 { flap.wait -= seconds; return }
        if flap.next == nil {
            if flap.now == flap.goal, flap.left <= 0 { return }
            // The platform only looks among its own: a number, not a word.
            let order = flap === platform ? ["9", Self.sunny, " "] : flap.size == .big ? Self.bigLetters : Self.letters
            flap.next = flap.left > 1 ? order.randomElement() : flap.goal
            flap.left -= 1
            flap.turn = 0
        }
        flap.turn += seconds / (flap.size == .big ? 0.105 : 0.075)
        if flap.turn >= 1, let next = flap.next { (flap.now, flap.next) = (next, nil) }
    }

    // MARK: - Each frame

    private func view(_ frame: StageFrame) -> some View {
        advance(frame)
        // The sun comes out when the letters have landed.
        let up = step == .done ? 1 - pow(1 - min(1, max(0, (since - 1.1) / 1.3)), 3) : 0
        return ZStack(alignment: .topLeading) {
            if let beam {
                if up > 0 { Canvas { context, _ in self.dawn(context, up, frame.beat) } }
                layer(beam)
            }
            layer(board)
            Canvas { context, _ in
                let cue = context.environment.boardCue
                if self.printed { self.roll(context, frame, up, cue) }
                else if up > 0 {
                    context.fill(Path(CGRect(x: 80, y: 109, width: 600, height: 13)), with: .radialGradient(
                        Gradient(colors: [Color(rgb: 0xFFB446, 0.55 * up), Color(rgb: 0xFF961E, 0)]), center: CGPoint(x: 380, y: 108), startRadius: 0, endRadius: 300))
                }
                self.arrow(context)
                if let sixth = self.sixth { context.draw(Image(decorative: sixth.board, scale: 2), in: Self.fifth.offsetBy(dx: 19.4, dy: 0)) }
                for flap in self.flaps {
                    let turn = self.printed ? 0 : cue?.flip(flap.place) ?? 0
                    self.deck.draw(flap, in: context, shade: self.printed ? 0.5 : 1, closing: turn)
                }
                if let sixth = self.sixth { context.draw(Image(decorative: sixth.seams, scale: 2), in: Self.fifth.offsetBy(dx: 19.4, dy: 0)) }
                for (i, row) in self.rows.enumerated() {
                    self.lamp(context, row, frame, dim: self.printed ? 0 : cue?.dim(i) ?? 0)
                }
            }
            layer(seams)
        }
        .frame(width: Self.size.width, height: Self.size.height, alignment: .topLeading)
    }

    private func layer(_ image: CGImage) -> some View {
        Image(decorative: image, scale: 1).resizable().interpolation(.high).frame(width: Self.size.width, height: Self.size.height)
    }

    private func sun(_ context: GraphicsContext, _ x: Double, _ y: Double, _ radius: Double) {
        let colors = printed ? [Color(rgb: 0xF2A93B), Color(rgb: 0xF2A93B)] : [Color(rgb: 0xFFCF70), Color(rgb: 0xEE8D1A)]
        context.fill(Path(ellipseIn: CGRect(x: x - radius, y: y - radius, width: radius * 2, height: radius * 2)),
                     with: .linearGradient(Gradient(colors: colors), startPoint: CGPoint(x: x, y: y - radius), endPoint: CGPoint(x: x, y: y + radius)))
    }

    /// Behind the beam, on the steel board.
    private func dawn(_ context: GraphicsContext, _ up: Double, _ beat: Double) {
        let y = 232 - up * 102, light = up * (0.85 + 0.15 * beat)
        context.fill(Path(ellipseIn: CGRect(x: 252, y: y - 128, width: 256, height: 256)), with: .radialGradient(
            Gradient(stops: [.init(color: Color(rgb: 0xFFAA32, 0.5 * light), location: 0.55), .init(color: Color(rgb: 0xFF961E, 0), location: 1)]),
            center: CGPoint(x: 380, y: y), startRadius: 0, endRadius: 128))
        sun(context, 380, y, 98)
    }

    /// Down the rails, on the poster.
    private func roll(_ context: GraphicsContext, _ frame: StageFrame, _ rise: Double, _ cue: BoardCue?) {
        // Once the rails cross the page they belong above the controls.
        if let cue, cue.struck { return }
        let up = max(rise, cue?.lift ?? 0)
        let down = switch step { case .done: 0.86 + 0.14 * up; case .installing: 0.86 * frame.progress; case .welcome: 0.0 }
        let run = cue?.run ?? 0, pulse = cue?.pulse ?? 0
        let radius = 30 + 25 * up + 1.2 * frame.beat * frame.drive + 6 * pulse
        sun(context, 372 + down * 130 + run, 36 + down * 120 + run, radius)
        BoardExit.rails(context, offset: 0, end: 204 + run, width: 11 + 2 * pulse)
    }

    /// From this file to this Mac.
    private func arrow(_ context: GraphicsContext) {
        var arrow = Path()
        arrow.addLines([CGPoint(x: 317, y: 258.5), CGPoint(x: 339, y: 258.5)])
        arrow.addLines([CGPoint(x: 332, y: 252.5), CGPoint(x: 339, y: 258.5), CGPoint(x: 332, y: 264.5)])
        context.stroke(arrow, with: .color(Color(rgb: printed ? 0x141414 : 0xFFB23E)), style: StrokeStyle(lineWidth: 2.4, lineCap: .round, lineJoin: .round))
    }

    private func lamp(_ context: GraphicsContext, _ row: Row, _ frame: StageFrame, dim: Double) {
        func dot(_ radius: Double) -> Path { Path(ellipseIn: CGRect(x: 479.6 - radius, y: row.lamp - radius, width: radius * 2, height: radius * 2)) }
        context.fill(dot(4.6), with: .color(printed ? Color(rgb: 0x141414, 0.2) : Color(rgb: 0x2B2417)))
        let light = switch row.stage { case 2: 1.0; case 1: frame.moves ? 0.35 + 0.65 * frame.beat : 0.7; default: 0.0 }
        let on = light * (1 - dim)
        guard on > 0 else { return }
        if !printed { for i in [3.0, 2, 1] { context.fill(dot(4.6 + i * 1.8), with: .color(Color(rgb: 0xFFA21F, 0.11 * on))) } }
        context.fill(dot(4.6), with: .color(Color(rgb: printed ? 0xE58F1C : 0xFFC05A, on)))
    }
}

extension Color {
    init(rgb: UInt32, _ opacity: Double = 1) {
        self.init(.sRGB, red: Double(rgb >> 16 & 0xFF) / 255, green: Double(rgb >> 8 & 0xFF) / 255, blue: Double(rgb & 0xFF) / 255, opacity: opacity)
    }
}
