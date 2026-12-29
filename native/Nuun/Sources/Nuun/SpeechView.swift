import AppKit
import AVKit
import NuMacShell
import SwiftUI
import NuunCore

// Lo dicho (docs/features/day-and-search.md §2): searching what was said in the backed-up videos and in the notes, and
// the video at that minute. The index is the engine's and stays on this Mac; nothing here transcribes or changes a file.

/// The search, what is in view and its player. It lives in `Model`, so the search is still there after a visit elsewhere.
@MainActor @Observable final class SpeechStore {
    var filter = SpeechFilter()
    var page = SpeechPage()
    var loading = false
    var loaded = false
    /// Reading Clipper's and MEDIA's transcripts that are new.
    var indexing = false
    var status = ""
    /// Videos whose transcripts are only on this Mac (SpeechBackupView.swift).
    private(set) var unsaved = 0
    private(set) var selectedID: String?
    /// The line the person chose, which the list keeps in view.
    private(set) var line: Int?
    private(set) var clip: SpeechClip?
    private(set) var player: AVPlayer?
    private(set) var unplayable = false
    /// The last video could be shown: its place is kept while the next one opens, and nothing jumps.
    private(set) var showsVideo = true
    /// The line being said while the video plays.
    private(set) var playingLine: Int?

    /// The words of the last answer.
    @ObservationIgnored private var landed = ""
    @ObservationIgnored private var reads = LatestRead()
    @ObservationIgnored private var clips = LatestRead()
    @ObservationIgnored private var indexedAt: ContinuousClock.Instant?
    @ObservationIgnored private var clock: Any?
    @ObservationIgnored private var watching: Task<Void, Never>?
    @ObservationIgnored private weak var model: Model?

    init(model: Model) { self.model = model }

    var selected: SpeechGroup? { page.groups.first { $0.id == selectedID } }

    func search() async {
        guard let client = model?.client else { return }
        let ticket = reads.begin()
        loading = true
        defer { if reads.isCurrent(ticket) { loading = false } }
        do {
            let page = SpeechPage(try await client.call("speech_search", filter.params(now: Date.now.timeIntervalSince1970)))
            guard reads.isCurrent(ticket) else { return }
            let before = selected?.clip, asked = filter.query != landed
            landed = filter.query
            if self.page != page { self.page = page }
            unsaved = page.unsaved
            loaded = true
            if let selected {
                // Read again since: its lines may be others.
                if selected.clip != before { await show(selected, line: line) }
                // Other words in the same video: where these ones are.
                else if asked, !selected.hits.contains(where: { $0.line == line }) { await show(selected, line: selected.hits.first?.line) }
            } else if let first = page.groups.first { await show(first, line: first.hits.first?.line) }
            else { deselect() }
        } catch is CancellationError {
        } catch { if reads.isCurrent(ticket) { status = error.localizedDescription } }
    }

    /// Looks for new transcripts, at most every ten minutes unless asked, and searches again if there were any. Inicio
    /// asks less often and does not search: it only wants `unsaved`.
    func index(asked: Bool = false, every pause: Duration = .seconds(600), searching: Bool = true) async {
        guard let model, !indexing else { return }
        if !asked, let indexedAt, .now - indexedAt < pause { return }
        indexing = true
        defer { indexing = false }
        do {
            // On its own: a copy that starts must not stop it, nor wait for it.
            let answer = try await model.oneShot("speech_refresh", [:])
            indexedAt = .now
            // Null when Clipper did not answer: what was known stays.
            if answer["unsaved"] != .null { unsaved = Int(answer["unsaved"].double) }
            if searching { await search() }
        } catch { if searching, (error as? BackendFailure)?.code != "speech_busy" { status = error.localizedDescription } }
    }

    /// While the view is open: again when notes may have changed (as the Bandeja) or nüün comes back to the front.
    func follow() async {
        let signal = TrayChangeSignal([(DistributedNotificationCenter.default(), Tray.naviChanged),
                                       (DistributedNotificationCenter.default(), Tray.itemsChanged),
                                       (NotificationCenter.default, NSApplication.didBecomeActiveNotification)])
        defer { signal.stop() }
        for await _ in signal.changes {
            try? await Task.sleep(for: .milliseconds(150))
            guard !Task.isCancelled else { return }
            await search()
        }
    }

    /// Lets go of the video before its disk leaves: an open file would keep it from being ejected.
    func releaseOnUnmount() async {
        for await note in NSWorkspace.shared.notificationCenter.notifications(named: NSWorkspace.willUnmountNotification) {
            guard let volume = note.userInfo?[NSWorkspace.volumeURLUserInfoKey] as? URL, let path = clip?.path,
                  path.hasPrefix(volume.path + "/") else { continue }
            stop()
            if let selected { try? await Task.sleep(for: .seconds(2)); await show(selected, line: line) }
        }
    }

    func show(_ group: SpeechGroup, line: Int?) async {
        let same = selectedID == group.id && clip != nil && player != nil
        selectedID = group.id; self.line = line
        if same, let line { return jump(to: line, play: false) }
        stop(); clip = nil
        let ticket = clips.begin()
        guard !group.isNote, let client = model?.client else { return }
        do {
            let clip = SpeechClip(try await client.call("speech_lines", ["clip": .integer(Int64(group.clip))]))
            guard clips.isCurrent(ticket) else { return }
            self.clip = clip
            showsVideo = !clip.path.isEmpty
            if showsVideo { open(URL(fileURLWithPath: clip.path)) }
            if let line { jump(to: line, play: false) }
        } catch is CancellationError {
        } catch { if clips.isCurrent(ticket) { status = error.localizedDescription } }
    }

    private func deselect() { selectedID = nil; line = nil; clip = nil; stop() }

    /// The view came back: the video again, where it was asked.
    func resume() async {
        if player == nil, let selected, !selected.isNote { await show(selected, line: line) }
    }

    func jump(to line: Int, play: Bool) {
        self.line = line; playingLine = nil
        guard let player, let start = clip?.lines.first(where: { $0.id == line })?.start else { return }
        player.seek(to: CMTime(seconds: start, preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
        if play { player.play() }
    }

    private func open(_ url: URL) {
        let item = AVPlayerItem(url: url)
        let player = PlaybackRegistry.shared.tracked(AVPlayer(playerItem: item))
        self.player = player; unplayable = false
        clock = player.addPeriodicTimeObserver(forInterval: CMTime(value: 1, timescale: 4), queue: .main) { [weak self] time in
            MainActor.assumeIsolated {
                guard let self, let player = self.player, player.rate != 0, let now = self.clip?.line(at: time.seconds), now != self.playingLine else { return }
                self.playingLine = now
            }
        }
        watching = Task { [weak self] in
            for await status in item.publisher(for: \.status).values where status == .failed {
                self?.stop(); self?.unplayable = true
                return
            }
        }
    }

    func stop() {
        watching?.cancel(); watching = nil
        if let clock { player?.removeTimeObserver(clock) }
        clock = nil
        player?.pause(); player?.replaceCurrentItem(with: nil); player = nil
        playingLine = nil; unplayable = false
    }
}

struct SpeechView: View {
    @Environment(\.creatorPalette) private var palette
    @Bindable var model: Model
    @Bindable private var store: SpeechStore
    @FocusState private var searching: Bool

    init(model: Model) {
        _model = Bindable(model)
        _store = Bindable(model.speech)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            PageHeader(title: "Lo dicho", subtitle: "Busca lo que dijiste en tus videos y tus notas") {
                if store.loading || store.indexing { ProgressView().controlSize(.small) }
                SquareIconButton("Buscar transcripciones nuevas", systemImage: "arrow.clockwise") { Task { await store.index(asked: true) } }
                    .disabled(store.indexing)
            }
            filters
            if !store.status.isEmpty { Nu9veBanner(.warning, message: store.status) { store.status = "" } }
            content.frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            footer
        }
        .padding(.horizontal, 20).padding(.top, 14).padding(.bottom, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .task(id: store.filter) {
            if store.loaded { try? await Task.sleep(for: .milliseconds(220)) }
            guard !Task.isCancelled else { return }
            await store.search()
        }
        .task { searching = true; await store.resume(); await store.index() }
        .task { await store.follow() }
        .task { await store.releaseOnUnmount() }
        .onDisappear { store.stop() }
    }

    private var filters: some View {
        HStack(spacing: 8) {
            TextField("Palabras, o una frase entre comillas", text: $store.filter.query).textFieldStyle(.roundedBorder)
                .focused($searching).frame(minWidth: 180)
            SkinTabs("Dónde buscar", selection: $store.filter.kind,
                     tabs: [SkinTab(.all, "Todo"), SkinTab(.video, "Videos"), SkinTab(.note, "Notas")])
            Menu {
                Button("Todos los proyectos") { store.filter.project = "" }
                Divider()
                ForEach(store.page.projects, id: \.self) { name in Button { store.filter.project = name } label: { Text(verbatim: name) } }
            } label: {
                if store.filter.project.isEmpty { Text("Proyecto") } else { Text(verbatim: store.filter.project).lineLimit(1) }
            }
            .frame(maxWidth: 170).fixedSize(horizontal: true, vertical: false).disabled(store.page.projects.isEmpty)
            Picker("Fecha", selection: $store.filter.span) {
                Text("Cualquier fecha").tag(SpeechFilter.Span.always)
                Text("Últimos 30 días").tag(SpeechFilter.Span.month)
                Text("Últimos 3 meses").tag(SpeechFilter.Span.quarter)
                Text("Último año").tag(SpeechFilter.Span.year)
            }
            .labelsHidden().fixedSize()
        }
    }

    @ViewBuilder private var content: some View {
        if !store.loaded {
            Spacer()
        } else if store.page.videos + store.page.notes == 0 {
            if store.indexing { empty("Leyendo tus transcripciones…", "text.magnifyingglass") }
            else { empty("Aquí se busca en los videos respaldados que Clipper ya transcribió, y en tus notas.", "text.magnifyingglass") }
        } else if !store.page.searched {
            empty("Escribe una palabra o una frase que hayas dicho.", "text.magnifyingglass")
        } else if store.page.groups.isEmpty {
            if store.filter.narrowed {
                Nu9veEmptyState("Nadie lo dijo con estos filtros.", systemImage: "line.3.horizontal.decrease.circle",
                                action: Nu9veInlineAction("Quitar los filtros") { let query = store.filter.query; store.filter = SpeechFilter(); store.filter.query = query })
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else { empty("No está en lo transcrito. Prueba con menos palabras.", "text.magnifyingglass") }
        } else {
            HStack(alignment: .top, spacing: 12) {
                results.frame(width: 340)
                if let group = store.selected {
                    detail(group).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                }
            }
        }
    }
    private func empty(_ message: LocalizedStringKey, _ symbol: String) -> some View {
        Nu9veEmptyState(message, systemImage: symbol).frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var footer: some View {
        HStack(spacing: 6) {
            if store.loaded {
                Text("Se puede buscar en \(videos) y \(notes).")
                if store.unsaved > 0 {
                    Text(store.unsaved == 1 ? "1 transcripción está sólo en esta Mac." : "Lo dicho en \(store.unsaved) videos está sólo en esta Mac.")
                    Button("Respaldar…") { model.openSpeechBackup() }.buttonStyle(.link)
                }
                if store.page.clipper == "failed" {
                    Text("Clipper no pudo dar su lista de transcripciones; actualízalo para sumar lo nuevo.").foregroundStyle(palette.warning)
                }
            }
        }
        .font(.caption).foregroundStyle(.secondary).lineLimit(1)
        .help("Sólo se busca en lo que Clipper ya transcribió. El índice se queda en esta Mac.")
    }
    private var videos: String {
        let count = store.page.videos == 1 ? String(localized: "1 video") : String(localized: "\(store.page.videos) videos")
        return store.page.seconds < 60 ? count : count + " (" + DayText.length(store.page.seconds) + ")"
    }
    private var notes: String { store.page.notes == 1 ? String(localized: "1 nota") : String(localized: "\(store.page.notes) notas") }

    // MARK: Results

    private var results: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 8) {
                ForEach(store.page.groups) { group in result(group) }
                if store.page.found > store.page.groups.count {
                    Text("Hay \(store.page.found - store.page.groups.count) más; agrega palabras para acotar.").font(.caption).foregroundStyle(.secondary)
                        .padding(.horizontal, 8)
                }
            }
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .modifier(Panel(padding: 8))
    }

    private func result(_ group: SpeechGroup) -> some View {
        let selected = group.id == store.selectedID
        return VStack(alignment: .leading, spacing: 2) {
            Button { Task { await store.show(group, line: group.hits.first?.line) } } label: {
                VStack(alignment: .leading, spacing: 1) {
                    HStack(spacing: 5) {
                        Image(systemName: symbol(group)).foregroundStyle(.secondary)
                        Text(verbatim: title(group)).fontWeight(.medium).lineLimit(1).truncationMode(.middle)
                        Spacer(minLength: 0)
                        if group.count > 1 { Text(verbatim: "\(group.count)").font(.caption).monospacedDigit().foregroundStyle(.secondary) }
                    }
                    Text(verbatim: about(group)).font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain).accessibilityAddTraits(selected ? .isSelected : [])
            // Three are enough to recognize it; the rest are in the video, marked.
            ForEach(group.hits.prefix(selected ? 8 : 3)) { hit in
                Button { Task { await store.show(group, line: hit.line) } } label: {
                    HStack(alignment: .firstTextBaseline, spacing: 6) {
                        if let start = hit.start { Text(verbatim: SpeechTime.clock(start)).monospacedDigit().foregroundStyle(.secondary) }
                        Text(marked(hit)).lineLimit(2).multilineTextAlignment(.leading)
                        Spacer(minLength: 0)
                    }
                    .font(.callout).padding(.horizontal, 5).padding(.vertical, 2)
                    .background(selected && hit.line == store.line ? palette.accentSoft : .clear, in: palette.control)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
            }
        }
        .padding(.horizontal, 8).padding(.vertical, 6)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(selected ? palette.accentSoft.opacity(0.5) : .clear, in: palette.control)
    }
    private func symbol(_ group: SpeechGroup) -> String { group.isNote ? (group.voice ? "waveform" : "note.text") : "video" }
    private func title(_ group: SpeechGroup) -> String { group.name.isEmpty ? (group.noteLines.first ?? String(localized: "Nota")) : group.name }
    private func about(_ group: SpeechGroup) -> String {
        [group.at.map(DayText.day), group.project.isEmpty ? String(localized: "Sin proyecto") : group.project].compactMap { $0 }.joined(separator: " · ")
    }
    private func marked(_ hit: SpeechHit) -> AttributedString {
        hit.parts.reduce(into: AttributedString()) { text, part in
            var piece = AttributedString(part.text)
            if part.match { piece.font = .callout.bold(); piece.underlineStyle = .single }
            text += piece
        }
    }

    // MARK: The video or the note

    private func detail(_ group: SpeechGroup) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            if !group.isNote { screen(group) }
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(verbatim: title(group)).font(.headline).lineLimit(1).truncationMode(.middle).textSelection(.enabled)
                Text(verbatim: about(group)).font(.callout).foregroundStyle(.secondary).lineLimit(1).layoutPriority(-1)
                Spacer(minLength: 0)
            }
            lines(group)
            actions(group)
        }
        .modifier(Panel())
    }

    /// The video; without one to show, a line that says why, and the room goes to what was said.
    @ViewBuilder private func screen(_ group: SpeechGroup) -> some View {
        if let clip = store.clip, store.player == nil {
            Label {
                if store.unplayable { Text("Este formato no se puede reproducir aquí.") }
                else if clip.volumes.isEmpty { Text("El video ya no está en ningún disco registrado.") }
                else { Text("Conecta \(clip.volumes.formatted(.list(type: .or))) para ver el video.") }
            } icon: { Image(systemName: store.unplayable ? "video.slash" : "externaldrive.badge.xmark") }
                .font(.callout).foregroundStyle(.secondary)
                .padding(.horizontal, 10).padding(.vertical, 8).frame(maxWidth: .infinity, alignment: .leading)
                .background(palette.raised.opacity(0.5), in: palette.control)
        } else if store.player != nil || store.showsVideo {
            ZStack {
                Color.black
                if let player = store.player { InlinePlayerView(player: player) }
            }
            // Wide enough to see, never so tall that what was said does not fit.
            .aspectRatio(16 / 9, contentMode: .fit).clipShape(palette.control)
            .frame(maxWidth: .infinity, maxHeight: 330)
        }
    }

    private func lines(_ group: SpeechGroup) -> some View {
        let rows = group.isNote ? group.noteLines.enumerated().map { SpeechRow(id: $0.offset, text: $0.element, start: nil) }
            : (store.clip?.lines ?? []).map { SpeechRow(id: $0.id, text: $0.text, start: $0.start) }
        let hits = Dictionary(group.hits.map { ($0.line, $0) }) { first, _ in first }
        let now = store.playingLine ?? store.line
        return ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 1) {
                    ForEach(rows) { row in line(row, hit: hits[row.id], current: row.id == now) }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .onChange(of: now) { if let now { withAnimation(nil) { proxy.scrollTo(now, anchor: .center) } } }
            .onChange(of: rows.count, initial: true) { if let now { proxy.scrollTo(now, anchor: .center) } }
        }
        .id(group.id)
    }
    @ViewBuilder private func line(_ row: SpeechRow, hit: SpeechHit?, current: Bool) -> some View {
        // A match said across two lines marks the first with both; here each line is only its own.
        let exact = hit.flatMap { $0.text == row.text ? $0 : nil }
        let label = HStack(alignment: .firstTextBaseline, spacing: 8) {
            if let start = row.start {
                Text(verbatim: SpeechTime.clock(start)).font(.caption).monospacedDigit().foregroundStyle(.secondary).frame(width: 46, alignment: .trailing)
            }
            Group { if let exact { Text(marked(exact)) } else { Text(verbatim: row.text).fontWeight(hit == nil ? .regular : .medium) } }
                .font(.callout).multilineTextAlignment(.leading).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 6).padding(.vertical, 3)
        .background(current ? palette.accentSoft : .clear, in: palette.control)
        .contentShape(Rectangle())
        if row.start != nil, store.player != nil {
            Button { store.jump(to: row.id, play: true) } label: { label }.buttonStyle(.plain).help("Reproducir desde aquí")
        } else { label.textSelection(.enabled) }
    }

    private func actions(_ group: SpeechGroup) -> some View {
        HStack(spacing: 8) {
            if group.isNote {
                Button("Abrir en la Bandeja", systemImage: "tray.2") { model.trayTarget = "\(group.app)/\(group.noteID)"; model.open(.items) }
            } else {
                if group.at != nil {
                    Button("Ver en Jornadas", systemImage: LibrarySection.days.symbol) { model.daysTarget = group.assetID; model.open(.days) }
                }
                if let path = store.clip?.path, !path.isEmpty {
                    SquareIconButton("Mostrar en Finder", systemImage: "folder") { NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: path)]) }
                }
                Spacer(minLength: 0)
                copy(group)
            }
        }
    }

    /// The whole video to a work disk, as Archivos does it.
    @ViewBuilder private func copy(_ group: SpeechGroup) -> some View {
        let disks = model.volumes.filter { $0["role"].string == "work" }
        let disk = disks.first { $0["id"].string == model.work }
        if model.runningAction == "deliver" {
            ProgressView().controlSize(.small)
            Button("Pausar") { model.client?.cancel() }
        } else if !disks.isEmpty {
            if model.assets.first(where: { $0["id"].string == group.assetID })?["work_delivery_status"].string == "ready" {
                Label("Ya tiene copia para editar", systemImage: "checkmark.circle").font(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
            Picker("SSD", selection: $model.work) {
                Text("Sin SSD").tag("")
                ForEach(disks, id: \.["id"].string) { value in
                    Text(value["name"].string + (value["online"].bool ? "" : " · " + String(localized: "desconectado"))).tag(value["id"].string)
                }
            }
            .labelsHidden().frame(maxWidth: 150)
            Button("Copiar al SSD", systemImage: "externaldrive.badge.plus") { model.deliver([group.assetID]) }
                .buttonStyle(Nu9veButtonStyle(prominent: true)).disabled(disk?["online"].bool != true || model.busy)
                .help("Copia el video completo, verificado")
        }
    }
}

private struct SpeechRow: Identifiable {
    let id: Int
    let text: String
    let start: Double?
}
