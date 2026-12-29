import AppKit
import NuMacShell
import SwiftUI
import NuunCore

// Jornadas (docs/features/day-and-search.md §1): what was recorded in one outing, together, on a timeline by source.
// Opening it reads the catalog and the notes, never a disk. A project is assigned only to what is not backed up yet:
// a devyat session's tag, nüün's annotation of a note, or the clips of the card as Ingreso has them.

extension Model {
    /// The clips of the source Ingreso has read, as `days` takes them; nothing while there is none.
    var dayCard: [JSONValue] {
        guard sourceKind == "card", contentLoaded else { return [] }
        return units.filter { !$0.isSupport && !$0.discard }.map { unit in
            .object(["id": .string(unit.id), "created_at": .string(unit.createdAt), "path": .string(unit.previewPath ?? unit.paths.first ?? ""),
                     "camera": .string(unit.camera == "auto" ? unit.detectedFamily : unit.camera), "kind": .string(unit.category),
                     "project": .string(unit.project.isEmpty ? project : unit.project)])
        }
    }
    /// What changes the answer of `days` from this window; a new value is a reason to read again.
    var daysRevision: Int {
        var hasher = Hasher()
        for capture in pendingCaptures { hasher.combine(capture["session_id"].string); hasher.combine(capture["tag"]["name"].string) }
        hasher.combine(assets.count)
        if sourceKind == "card", contentLoaded {
            hasher.combine(loadedSourceKey); hasher.combine(project)
            for unit in units { hasher.combine(unit.id); hasher.combine(unit.project); hasher.combine(unit.discard); hasher.combine(unit.camera) }
        }
        return hasher.finalize()
    }
    /// Reads a connected card from Jornadas: the same reading as Ingreso's, without leaving this view.
    func readCardForDays(_ path: String) {
        guard !ingestLocked else { return }
        if source != path || sourceKind != "card" {
            // What was already chosen for that card in Ingreso stays.
            if ingestDrafts[path] != nil { restoreIngestDraft(path) } else { useCard(path, inspectAutomatically: false) }
            open(.days)
        }
        if !contentLoaded { discover() }
    }
    func cardTitle(_ path: String) -> String {
        let name = card(path)?["name"].string ?? ""
        return name.isEmpty ? URL(fileURLWithPath: path).lastPathComponent : name
    }
}

/// The state of the view: what `days` answered, the outing and the blocks in view, and what can be taken back.
@MainActor @Observable final class DaysStore {
    /// One assignment as it was before, for «Deshacer».
    struct Assignment {
        var project: String
        var tags: [JSONValue] = []
        var notes: [(target: JSONValue, before: JSONValue)] = []
        var units: [(id: String, project: String)] = []
        var isEmpty: Bool { tags.isEmpty && notes.isEmpty && units.isEmpty }
    }

    var page = DaysPage()
    var waitingOnly = false
    var project = ""
    var outingID: String?
    var picked: Set<String> = []
    var loading = false
    var loaded = false
    var busy = false
    var status = ""
    private(set) var assignments: [Assignment] = []
    private(set) var previews: [String: URL] = [:]
    /// Assets already asked for, found or not: a disconnected disk is not asked again for each click.
    @ObservationIgnored private var asked: Set<String> = []
    @ObservationIgnored private var reads = LatestRead()
    @ObservationIgnored private weak var model: Model?

    #if DEBUG
    /// The blocks a catalog capture shows picked (QAScreens).
    static var pickedForQA: Set<String> = []
    init(model: Model) { self.model = model; picked = Self.pickedForQA }
    #else
    init(model: Model) { self.model = model }
    #endif

    var shown: [DayOuting] { page.shown(waiting: waitingOnly, project: project) }
    var outing: DayOuting? { shown.first { $0.id == outingID } ?? shown.first }
    var blocks: [DayBlock] { outing?.blocks.filter { picked.contains($0.id) } ?? [] }

    func load() async {
        guard let model, let client = model.client else { return }
        let ticket = reads.begin()
        loading = true
        defer { if reads.isCurrent(ticket) { loading = false } }
        var params: [String: JSONValue] = ["override": .string(model.captureRoot), "nearby_sessions": RemoteCaptures.nearby(model.remoteCaptureDevices)]
        let card = model.dayCard
        if !card.isEmpty { params["card"] = .array(card) }
        do {
            let page = DaysPage(try await client.call("days", params))
            guard reads.isCurrent(ticket) else { return }
            let before = outing
            if self.page != page { self.page = page }
            outingID = page.following(before, in: shown)?.id
            picked.formIntersection(Set(outing?.blocks.map(\.id) ?? []))
            if let target = model.daysTarget {
                model.daysTarget = nil
                if let outing = page.outings.first(where: { $0.blocks.contains { $0.assets.contains(target) } }) {
                    show(outing)
                    picked = Set(outing.blocks.filter { $0.assets.contains(target) }.map(\.id))
                }
            }
            loaded = true
        } catch is CancellationError {
        } catch { if reads.isCurrent(ticket) { status = error.localizedDescription } }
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
            await load()
        }
    }

    func show(_ outing: DayOuting) { outingID = outing.id; picked = [] }

    func pick(_ block: DayBlock, adding: Bool) {
        if !adding { picked = [block.id] }
        else if picked.contains(block.id) { picked.remove(block.id) }
        else { picked.insert(block.id) }
    }

    /// Gives a project to what is not backed up in `blocks`. Whatever was written before a failure can be taken back.
    func assign(_ name: String, country: String = "", to blocks: [DayBlock]) async {
        let blocks = blocks.filter(\.assignable)
        guard let model, let client = model.client, !busy, !blocks.isEmpty else { return }
        busy = true; status = ""
        defer { busy = false }
        var done = Assignment(project: name)
        do {
            // The name as it is saved, the same one for the three kinds.
            let project = try await client.call("project_preview", ["name": .string(name)])["name"].string
            done.project = project
            let sessions = blocks.flatMap(\.sessions)
            if !sessions.isEmpty {
                let ids = sessions.map { $0["session_id"] }
                let saved = try await client.call("save_capture_tags", [
                    "session_ids": .array(ids), "project": .string(project), "country": .string(country.isEmpty ? model.country : country)])
                done.tags = sessions.map { .object(["session_id": $0["session_id"], "tag": $0["tag"], "expected": saved]) }
                model.applyTag(Set(ids.map { $0.string.lowercased() }), saved)
                model.captureChanged([])
            }
            let clips = Set(blocks.flatMap(\.units))
            if !clips.isEmpty, !model.ingestLocked {
                done.units = model.units.filter { clips.contains($0.id) }.map { ($0.id, $0.project) }
                model.setProject(project, of: clips)
            }
            for note in blocks.flatMap(\.notes) {
                let answer = try await client.call("items_annotate", ["target": note, "set": .object(["project": .string(project)])])
                done.notes.append((note, answer["before"]))
            }
        } catch { status = error.localizedDescription }
        if !done.isEmpty { assignments.append(done) }
        if !done.notes.isEmpty { await model.refreshNotesReview() }
        await load()
    }

    /// Takes the last assignment back exactly as it was. A session named again since then stays, and says so.
    func undo() async {
        guard let model, let client = model.client, !busy, var last = assignments.last else { return }
        busy = true; status = ""
        defer { busy = false }
        do {
            if !last.tags.isEmpty {
                _ = try await client.call("capture_tags_restore", ["tags": .array(last.tags)])
                for tag in last.tags { model.applyTag([tag["session_id"].string.lowercased()], tag["tag"]) }
                model.captureChanged([])
                last.tags = []
            }
            while let note = last.notes.last {
                _ = try await client.call("items_annotate", ["target": note.target, "set": note.before, "replace": .bool(true)])
                last.notes.removeLast()
            }
            // Only the clips that still have what was given here.
            for (project, units) in Dictionary(grouping: last.units, by: \.project) {
                let ids = Set(units.map(\.id)).intersection(model.units.filter { $0.project == last.project }.map(\.id))
                model.setProject(project, of: ids)
            }
            assignments.removeLast()
        } catch {
            // What did come back is not taken back twice.
            assignments[assignments.count - 1] = last
            status = (error as? BackendFailure)?.code == "tag_changed"
                ? String(localized: "Esa sesión cambió de proyecto después; se queda como está.") : error.localizedDescription
            if (error as? BackendFailure)?.code == "tag_changed" { assignments[assignments.count - 1].tags = [] }
            if assignments.last?.isEmpty == true { assignments.removeLast() }
        }
        await model.refreshNotesReview()
        await load()
    }

    /// A few of what is backed up in the blocks in view, spread along them.
    var samples: [String] {
        let all = blocks.flatMap(\.assets)
        guard all.count > 8 else { return all }
        return (0..<8).map { all[$0 * (all.count - 1) / 7] }
    }
    func loadPreviews(_ ids: [String]) async {
        let missing = ids.filter { !asked.contains($0) }
        guard !missing.isEmpty, let client = model?.client else { return }
        guard let rows = try? await client.call("day_previews", ["assets": .array(missing.map(JSONValue.string))]).array else { return }
        asked.formUnion(missing)
        for row in rows where !row["path"].string.isEmpty { previews[row["asset_id"].string] = URL(fileURLWithPath: row["path"].string) }
    }
}

extension Model {
    /// The project of some clips of the source in Ingreso; a reviewed plan is no longer valid, as when it is edited there.
    func setProject(_ project: String, of ids: Set<String>) {
        guard !ids.isEmpty, !ingestLocked else { return }
        var next = units
        for index in next.indices where ids.contains(next[index].id) { next[index].project = project }
        if next != units { units = next }
    }
}

/// How a person reads an outing and its blocks.
@MainActor enum DayText {
    static func source(_ key: String) -> String {
        switch key {
        case "camera": String(localized: "Cámara")
        case "drone": String(localized: "Dron")
        case "360": "360°"
        case "audio": String(localized: "Audio")
        case "stalker": "devyat"
        case "note": String(localized: "Notas")
        default: String(localized: "Otros")
        }
    }
    static func symbol(_ key: String) -> String {
        switch key {
        case "camera": "video"
        case "drone": "airplane"
        case "360": "pano"
        case "audio": "waveform"
        case "stalker": "record.circle"
        case "note": "note.text"
        default: "doc"
        }
    }
    static func day(_ time: Double) -> String { Date(timeIntervalSince1970: time).formatted(.dateTime.weekday(.abbreviated).day().month(.abbreviated).year()) }
    static func longDay(_ time: Double) -> String { Date(timeIntervalSince1970: time).formatted(.dateTime.weekday(.wide).day().month(.wide).year()) }
    static func hour(_ time: Double) -> String { Date(timeIntervalSince1970: time).formatted(date: .omitted, time: .shortened) }
    static func hours(_ from: Double, _ to: Double) -> String { to - from < 60 ? hour(from) : hour(from) + " – " + hour(to) }

    /// «50 min», not «50:00»: next to the hours of the timeline that reads as one.
    static func length(_ seconds: Double) -> String {
        Duration.seconds(seconds).formatted(.units(allowed: [.hours, .minutes, .seconds], width: .abbreviated, maximumUnitCount: seconds < 600 ? 2 : seconds < 3600 ? 1 : 2))
    }

    static func count(_ block: DayBlock) -> String {
        switch block.source {
        case "stalker": block.end - block.start < 1 ? String(localized: "Sesión") : length(block.end - block.start)
        case "note": block.count == 1 ? String(localized: "1 nota") : String(localized: "\(block.count) notas")
        default: block.count == 1 ? String(localized: "1 toma") : String(localized: "\(block.count) tomas")
        }
    }
    static func state(_ block: DayBlock) -> String {
        switch block.state {
        case "session": String(localized: "sin respaldar")
        case "card": String(localized: "en la tarjeta, sin respaldar")
        case "note": block.project.isEmpty && !block.waiting ? String(localized: "revisada sin proyecto") : ""
        default: String(localized: "respaldado")
        }
    }
    static func why(_ near: DayBlock.Suggestion) -> String {
        if near.from == "manifest" { return String(localized: "Lo sugiere el manifiesto de la sesión") }
        let what = near.from == "stalker" ? String(localized: "una sesión de devyat") : String(localized: "otro material")
        return near.minutes == 0 ? String(localized: "Se grabó junto con \(what) de ese proyecto")
            : String(localized: "A \(Model.nearbyText(near.minutes)) de \(what) de ese proyecto")
    }
    static func project(_ block: DayBlock) -> String { block.project.isEmpty ? String(localized: "Sin proyecto") : block.project }
}

struct DaysView: View {
    @Environment(\.creatorPalette) private var palette
    @Bindable var model: Model
    @State private var store: DaysStore
    @State private var draft = ""

    init(model: Model) {
        _model = Bindable(model)
        _store = State(initialValue: DaysStore(model: model))
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            PageHeader(title: "Jornadas", subtitle: "Lo que grabaste en cada salida, junto") {
                if store.loading || store.busy { ProgressView().controlSize(.small) }
                if let last = store.assignments.last {
                    Button("Deshacer", systemImage: "arrow.uturn.backward") { Task { await store.undo() } }
                        .disabled(store.busy).help(Text(verbatim: last.project))
                }
                cardControls
            }
            if !store.status.isEmpty { Nu9veBanner(.warning, message: store.status) { store.status = "" } }
            if !model.discoveryError.isEmpty, model.sourceKind == "card" {
                Nu9veBanner(.warning, message: model.discoveryError, action: Nu9veInlineAction("Reintentar") { model.discover() })
            }
            if store.page.outings.isEmpty {
                if store.loaded {
                    Nu9veEmptyState("Lo que respaldes con fecha y hora aparecerá aquí, por salidas.", systemImage: LibrarySection.days.symbol)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else { Spacer() }
            } else {
                HStack(alignment: .top, spacing: 12) {
                    outings.frame(width: 236)
                    if let outing = store.outing {
                        VStack(alignment: .leading, spacing: 12) {
                            timeline(outing)
                            detail(outing)
                        }
                        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                    } else {
                        Nu9veEmptyState("Ninguna salida coincide con estos filtros.", systemImage: "line.3.horizontal.decrease.circle")
                            .frame(maxWidth: .infinity, maxHeight: .infinity)
                    }
                }
                .frame(maxHeight: .infinity, alignment: .top)
            }
        }
        .padding(.horizontal, 20).padding(.top, 14).padding(.bottom, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .task(id: model.daysRevision) { await store.load() }
        .task { await store.follow() }
    }

    // MARK: The card

    /// Reading a connected card, or going on with the one already read.
    @ViewBuilder private var cardControls: some View {
        let read = model.sourceKind == "card" && model.contentLoaded && !model.units.isEmpty
        if model.discoveryLoading {
            ProgressView().controlSize(.small)
            Text("Leyendo \(model.cardTitle(model.source))…").font(.callout).foregroundStyle(.secondary).lineLimit(1)
        } else if read {
            Button("Preparar en Ingreso", systemImage: "sdcard") { prepareCard([]) }
                .disabled(model.ingestLocked).help(cardHelp)
        }
        let unread = model.sourceCards.map { $0["path"].string }.filter { !read || $0 != model.source }
        if !model.discoveryLoading, !unread.isEmpty {
            if unread.count == 1 {
                Button("Leer \(model.cardTitle(unread[0]))", systemImage: "sdcard") { model.readCardForDays(unread[0]) }
                    .disabled(model.ingestLocked).help("Suma sus clips a la línea de tiempo; no copia ni borra nada")
            } else {
                Menu {
                    ForEach(unread, id: \.self) { path in Button(model.cardTitle(path)) { model.readCardForDays(path) } }
                } label: { Label("Leer una tarjeta", systemImage: "sdcard") }
                    .fixedSize().disabled(model.ingestLocked).help("Suma sus clips a la línea de tiempo; no copia ni borra nada")
            }
        }
    }
    private var cardHelp: String {
        var parts = [String(localized: "Abre \(model.cardTitle(model.source)) en Ingreso con el proyecto de cada bloque")]
        if store.page.cardAlready > 0 { parts.append(String(localized: "\(store.page.cardAlready) ya están en el respaldo y no se repiten aquí")) }
        if store.page.cardNoTime > 0 { parts.append(String(localized: "\(store.page.cardNoTime) sin hora no aparecen aquí")) }
        return parts.joined(separator: "\n")
    }
    /// The whole card goes to Ingreso, with `ids` selected there; each clip already has its project.
    private func prepareCard(_ ids: Set<String>) {
        model.route = .ingest
        model.goToStep(.content)
        model.typeFilter = ""; model.dayFilter = ""; model.sessionFilter = ""
        model.gridSelection = ids
    }

    // MARK: The outings

    private var outings: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                SkinTabs("Salidas", selection: $store.waitingOnly, tabs: [SkinTab(false, "Todas"), SkinTab(true, "Sin proyecto")])
                Spacer(minLength: 0)
                Menu {
                    Button("Todos los proyectos") { store.project = "" }
                    Divider()
                    ForEach(store.page.projects, id: \.self) { name in Button { store.project = name } label: { Text(verbatim: name) } }
                } label: { Image(systemName: store.project.isEmpty ? "folder" : "folder.fill") }
                    .menuIndicator(.hidden).fixedSize()
                    .help(store.project.isEmpty ? Text("Filtrar por proyecto") : Text(verbatim: store.project))
                    .accessibilityLabel("Filtrar por proyecto")
            }
            .controlSize(.small)
            if !store.project.isEmpty {
                HStack(spacing: 4) {
                    Text(verbatim: store.project).font(.caption).lineLimit(1).truncationMode(.middle)
                    SquareIconButton("Quitar el filtro", systemImage: "xmark") { store.project = "" }
                }
            }
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 2) {
                    ForEach(store.shown) { outing in
                        Button { store.show(outing) } label: { row(outing) }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(outing.id == store.outing?.id ? .isSelected : [])
                    }
                }
            }
            .frame(maxHeight: .infinity)
            if store.page.noTime > 0 {
                Text("\(store.page.noTime) archivos respaldados no dicen su hora").font(.caption).foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                    .help("La cámara no la guardó, así que no se colocan en ninguna salida. Están en Archivos.")
            }
        }
        .modifier(Panel(padding: 8))
    }

    private func row(_ outing: DayOuting) -> some View {
        let selected = outing.id == store.outing?.id
        return VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 5) {
                Text(verbatim: DayText.day(outing.start)).fontWeight(.medium).lineLimit(1)
                Spacer(minLength: 0)
                if outing.hasCard { Image(systemName: "sdcard").font(.caption).foregroundStyle(.secondary).help("Con clips de la tarjeta") }
                if outing.waiting > 0 {
                    Image(systemName: "circle.fill").font(.system(size: 7)).foregroundStyle(palette.warning)
                        .help("Tiene algo sin proyecto").accessibilityLabel("Tiene algo sin proyecto")
                }
            }
            HStack(spacing: 5) {
                Text(verbatim: DayText.hours(outing.start, outing.end)).monospacedDigit().lineLimit(1)
                Spacer(minLength: 0)
                ForEach(outing.sources, id: \.self) { key in
                    Image(systemName: DayText.symbol(key)).help(Text(verbatim: DayText.source(key))).accessibilityLabel(Text(verbatim: DayText.source(key)))
                }
            }
            .font(.caption).foregroundStyle(.secondary)
            if !outing.projects.isEmpty {
                Text(verbatim: outing.projects.joined(separator: ", ")).font(.caption).foregroundStyle(.secondary).lineLimit(1).truncationMode(.tail)
            }
        }
        .padding(.horizontal, 8).padding(.vertical, 6)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(selected ? palette.accentSoft : .clear, in: palette.control)
        .contentShape(Rectangle())
    }

    // MARK: The timeline

    private static let laneHeight: CGFloat = 26, laneName: CGFloat = 78, hourWidth: CGFloat = 62

    private func timeline(_ outing: DayOuting) -> some View {
        let scale = DayScale(outing, offset: Double(TimeZone.current.secondsFromGMT(for: Date(timeIntervalSince1970: outing.start))))
        return VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline, spacing: 8) {
                Text(verbatim: DayText.longDay(outing.start)).font(.headline).lineLimit(1)
                Text(verbatim: DayText.hours(outing.start, outing.end)).font(.callout).foregroundStyle(.secondary).monospacedDigit().lineLimit(1)
                Spacer(minLength: 8)
                if outing.waiting > 0 {
                    Button(outing.waiting == 1 ? String(localized: "Elegir el que falta") : String(localized: "Elegir los \(outing.waiting) sin proyecto")) {
                        store.picked = Set(outing.blocks.filter(\.waiting).map(\.id))
                    }
                    .buttonStyle(.link).font(.callout)
                }
            }
            GeometryReader { geometry in
                // Half an hour label past the last tick, as the first one has over the names.
                let width = max(60, geometry.size.width - Self.laneName - Self.hourWidth / 2)
                ScrollView {
                    VStack(alignment: .leading, spacing: 0) {
                        hours(scale, width: width)
                        ForEach(outing.lanes, id: \.source) { lane in
                            row(lane.source, lane.blocks, outing: outing, scale: scale, width: width)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .scrollBounceBehavior(.basedOnSize)
            }
            .frame(height: height(outing, scale))
            legend(outing)
        }
        .modifier(Panel())
    }
    /// The lanes at an ordinary width; one that needs more rows scrolls instead of pushing the detail out.
    private func height(_ outing: DayOuting, _ scale: DayScale) -> CGFloat {
        let rows = outing.lanes.reduce(0) { $0 + (scale.places($1.blocks, width: 520).map(\.row).max() ?? 0) + 1 }
        return min(18 + CGFloat(rows) * (Self.laneHeight + 4) + CGFloat(outing.lanes.count) * 5, 270)
    }

    private func hours(_ scale: DayScale, width: CGFloat) -> some View {
        // Every hour while they fit; else one of two.
        let every = scale.ticks.count > 1 && width / CGFloat(scale.ticks.count - 1) < Self.hourWidth ? 2 : 1
        return ZStack(alignment: .topLeading) {
            ForEach(Array(scale.ticks.enumerated()).filter { $0.offset % every == 0 }, id: \.element) { _, tick in
                Text(verbatim: DayText.hour(tick)).font(.caption2).foregroundStyle(.secondary).monospacedDigit().fixedSize()
                    .frame(width: Self.hourWidth)
                    .offset(x: Self.laneName + scale.fraction(tick) * width - Self.hourWidth / 2)
            }
        }
        .frame(width: Self.laneName + width, height: 18, alignment: .topLeading)
        .accessibilityHidden(true)
    }

    private func row(_ source: String, _ blocks: [DayBlock], outing: DayOuting, scale: DayScale, width: CGFloat) -> some View {
        let places = scale.places(blocks, width: width)
        let rows = (places.map(\.row).max() ?? 0) + 1
        let byID = Dictionary(blocks.map { ($0.id, $0) }) { first, _ in first }
        return VStack(alignment: .leading, spacing: 0) {
            Rectangle().fill(palette.line).frame(height: 1)
            HStack(alignment: .top, spacing: 0) {
                Label { Text(verbatim: DayText.source(source)) } icon: { Image(systemName: DayText.symbol(source)) }
                    .font(.caption).foregroundStyle(.secondary).lineLimit(1)
                    .frame(width: Self.laneName, height: Self.laneHeight, alignment: .leading)
                ZStack(alignment: .topLeading) {
                    ForEach(places, id: \.id) { place in
                        if let block = byID[place.id] {
                            tile(block, outing: outing, width: place.width)
                                .offset(x: place.x, y: CGFloat(place.row) * (Self.laneHeight + 4))
                        }
                    }
                }
                .frame(width: width, height: CGFloat(rows) * (Self.laneHeight + 4) - 4, alignment: .topLeading)
            }
            .padding(.vertical, 2)
        }
    }

    private func ink(_ project: String, _ outing: DayOuting) -> Int? { outing.projects.firstIndex(of: project) }

    private func tile(_ block: DayBlock, outing: DayOuting, width: CGFloat) -> some View {
        let index = ink(block.project, outing)
        let text = index.map { CreatorPalette.color(DayInk.text($0, roles: palette.roles)) } ?? palette.ink
        let fill = index.map { CreatorPalette.color(DayInk.tile($0, roles: palette.roles)) } ?? .clear
        let picked = store.picked.contains(block.id)
        let label = DayText.count(block), roomy = width >= (block.source == "stalker" ? 48 : 68)
        return Button {
            let flags = NSEvent.modifierFlags
            store.pick(block, adding: flags.contains(.command) || flags.contains(.shift))
        } label: {
            Group {
                if roomy { Text(verbatim: label).lineLimit(1).truncationMode(.tail) }
                else if block.source == "note" { Image(systemName: "note.text") }
                else if block.source == "stalker" { Image(systemName: "record.circle") }
                else { Text(verbatim: "\(block.count)").lineLimit(1).minimumScaleFactor(0.7) }
            }
            .font(.caption).monospacedDigit().foregroundStyle(text)
            .padding(.horizontal, roomy ? 6 : 2)
            .frame(width: width, height: Self.laneHeight, alignment: roomy ? .leading : .center)
            .background(fill, in: RoundedRectangle(cornerRadius: 4))
            // Without a project, a dashed outline: what is missing reads without its color.
            .overlay { RoundedRectangle(cornerRadius: 4).strokeBorder(text.opacity(block.project.isEmpty ? 0.8 : 0.55), style: StrokeStyle(lineWidth: 1, dash: block.project.isEmpty ? [4, 3] : [])) }
            .overlay { if picked { RoundedRectangle(cornerRadius: 4).strokeBorder(palette.accentText, lineWidth: 2.5) } }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(Text(verbatim: [DayText.source(block.source) + " · " + DayText.hours(block.start, block.end), label + " · " + DayText.project(block), block.title].filter { !$0.isEmpty }.joined(separator: "\n")))
        .accessibilityLabel(Text(verbatim: [DayText.source(block.source), DayText.hours(block.start, block.end), label, DayText.project(block)].joined(separator: ", ")))
        .accessibilityAddTraits(picked ? .isSelected : [])
    }

    private func legend(_ outing: DayOuting) -> some View {
        ScrollView(.horizontal) {
            HStack(spacing: 14) {
                ForEach(Array(outing.projects.enumerated()), id: \.element) { index, name in
                    HStack(spacing: 5) {
                        RoundedRectangle(cornerRadius: 2).fill(CreatorPalette.color(DayInk.tile(index, roles: palette.roles)))
                            .overlay { RoundedRectangle(cornerRadius: 2).strokeBorder(CreatorPalette.color(DayInk.text(index, roles: palette.roles)), lineWidth: 1) }
                            .frame(width: 11, height: 11)
                        Text(verbatim: name).lineLimit(1)
                    }
                }
                if outing.blocks.contains(where: { $0.project.isEmpty }) {
                    HStack(spacing: 5) {
                        RoundedRectangle(cornerRadius: 2).strokeBorder(palette.ink.opacity(0.8), style: StrokeStyle(lineWidth: 1, dash: [3, 2])).frame(width: 11, height: 11)
                        Text("Sin proyecto")
                    }
                }
            }
            .font(.caption).foregroundStyle(.secondary)
        }
        .scrollIndicators(.hidden)
    }

    // MARK: What is picked

    private func detail(_ outing: DayOuting) -> some View {
        let blocks = store.blocks
        return ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                if blocks.isEmpty {
                    Text("Elige un bloque para ver qué tiene. Con ⌘ eliges varios.").font(.callout).foregroundStyle(.secondary)
                } else {
                    heading(blocks)
                    let assignable = blocks.filter(\.assignable)
                    if !assignable.isEmpty { assignment(assignable, of: blocks) }
                    strip(blocks)
                    actions(blocks)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .modifier(Panel())
        .onChange(of: store.picked) { draft = "" }
        .task(id: store.samples) { await store.loadPreviews(store.samples) }
    }

    @ViewBuilder private func heading(_ blocks: [DayBlock]) -> some View {
        if blocks.count == 1, let block = blocks.first {
            VStack(alignment: .leading, spacing: 3) {
                Text(verbatim: DayText.source(block.source) + " · " + DayText.hours(block.start, block.end)).font(.headline).monospacedDigit()
                Text(verbatim: [DayText.count(block), DayText.project(block), DayText.state(block)].filter { !$0.isEmpty }.joined(separator: " · "))
                    .font(.callout).foregroundStyle(.secondary)
                if !block.title.isEmpty { Text(verbatim: block.title).font(.callout).textSelection(.enabled).lineLimit(3) }
                if block.floating {
                    Text("Su hora no dice de qué huso es; se toma como la de esta Mac.").font(.caption).foregroundStyle(.secondary)
                }
                if block.source == "stalker", block.end == block.start {
                    Text("El respaldo no dice cuánto duró; se marca sólo cuándo empezó.").font(.caption).foregroundStyle(.secondary)
                }
            }
        } else {
            VStack(alignment: .leading, spacing: 3) {
                Text("\(blocks.count) bloques").font(.headline)
                Text(verbatim: blocks.map { DayText.source($0.source) + " " + DayText.count($0) }.joined(separator: " · "))
                    .font(.callout).foregroundStyle(.secondary).lineLimit(2)
            }
        }
    }

    private func assignment(_ assignable: [DayBlock], of blocks: [DayBlock]) -> some View {
        let locked = store.busy || model.ingestLocked && assignable.contains { $0.state == "card" }
        // One suggestion for everything picked, or none: two different ones are the person's to split.
        let found = assignable.compactMap(\.suggestion)
        let near = found.first.flatMap { first in found.count == assignable.count && found.allSatisfy { $0.name == first.name } ? first : nil }
        func assign(_ name: String, _ country: String = "") {
            let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !name.isEmpty else { return }
            Task { await store.assign(name, country: country, to: assignable) }
        }
        return VStack(alignment: .leading, spacing: 8) {
            if let near {
                HStack(spacing: 8) {
                    Button { assign(near.name, near.country) } label: { Label("Asignar «\(near.name)»", systemImage: "folder").lineLimit(1) }
                        .buttonStyle(Nu9veButtonStyle(prominent: true))
                    if assignable.count == 1 { Text(verbatim: DayText.why(near)).font(.caption).foregroundStyle(.secondary).lineLimit(2) }
                }
            }
            HStack(alignment: .top, spacing: 8) {
                ProjectPicker(model: model, text: $draft, placeholder: near == nil ? "Proyecto" : "Otro proyecto", chips: 0, onPick: { assign($0) }) { assign(draft) }
                    .frame(maxWidth: 320)
                Button("Asignar") { assign(draft) }.disabled(draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
            if assignable.count < blocks.count {
                Text("Se asigna sólo a \(assignable.count) de \(blocks.count): lo respaldado conserva su proyecto.").font(.caption).foregroundStyle(.secondary)
            }
        }
        .disabled(locked)
    }

    /// A few pictures: of the backup if its disk is connected, of the card, or of the session.
    @ViewBuilder private func strip(_ blocks: [DayBlock]) -> some View {
        let saved = store.samples.compactMap { store.previews[$0] }
        let picked = Set(blocks.flatMap(\.units))
        let clips = picked.isEmpty ? [] : model.units.filter { picked.contains($0.id) && $0.previewPath != nil }.prefix(8).map(model.previewURL)
        let sessions = blocks.flatMap(\.sessions).compactMap { session in
            model.pendingCaptures.first { $0["session_id"].string.lowercased() == session["session_id"].string.lowercased() }.flatMap(model.capturePreviewURL)
        }
        let urls = sessions + clips + saved
        if !urls.isEmpty {
            ScrollView(.horizontal) {
                HStack(spacing: 8) {
                    ForEach(urls, id: \.self) { url in
                        Button { model.quickLookURL = url } label: { AssetThumbnail(url: url, height: 72).frame(width: 128) }
                            .buttonStyle(.plain).help("Vista rápida").accessibilityLabel(Text(verbatim: url.lastPathComponent))
                    }
                }
            }
            .scrollIndicators(.hidden)
        } else if !store.samples.isEmpty {
            Text("Conecta el disco de respaldo para ver sus miniaturas.").font(.caption).foregroundStyle(.secondary)
        }
    }

    private func actions(_ blocks: [DayBlock]) -> some View {
        let assets = blocks.flatMap(\.assets), sessions = blocks.flatMap(\.sessions), clips = Set(blocks.flatMap(\.units))
        return HStack(spacing: 8) {
            if !assets.isEmpty {
                Button("Ver en Archivos", systemImage: "square.stack") {
                    let projects = Set(blocks.filter { !$0.assets.isEmpty }.map(\.project))
                    model.openFiles(project: projects.count == 1 ? projects.first ?? "" : "")
                    model.selected = Set(assets)
                }
                .help("Quedan seleccionados ahí, para copiarlos o restaurarlos")
            }
            if !clips.isEmpty {
                Button("Preparar en Ingreso", systemImage: "sdcard") { prepareCard(clips) }.disabled(model.ingestLocked)
                    .help("Abre la tarjeta completa, con estos clips seleccionados")
            } else if sessions.count == 1, let session = sessions.first, let block = blocks.first(where: { !$0.sessions.isEmpty }) {
                Button("Preparar en Ingreso", systemImage: "record.circle") {
                    model.prepareSource(session["path"].string, kind: "stalker")
                    model.project = block.project
                    if !block.country.isEmpty { model.country = block.country }
                    model.goToStep(.content)
                }
                .disabled(model.ingestLocked || block.project.isEmpty)
            }
            if blocks.contains(where: { !$0.notes.isEmpty }) {
                Button("Abrir la Bandeja", systemImage: "tray.2") { model.open(.items) }
            }
        }
    }
}
