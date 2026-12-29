import AppKit
import Nu9veActionProgress
import NuMacShell
import SwiftUI
import NuunCore

// «Respaldar transcripciones» (docs/features/day-and-search.md, B2): what Clipper transcribed and only its cache on this
// Mac has, reviewed video by video and copied to MEDIA, verified. It opens from Lo dicho and from «Poner al día»; it
// never copies on its own, and nothing is deleted.

@MainActor @Observable final class SpeechBackupStore {
    private(set) var plan: SpeechBackupPlan?
    private(set) var loading = false
    private(set) var failure = ""
    /// The videos taken out.
    var out: Set<String> = []
    /// The sections that are open.
    var open: Set<String> = []
    private(set) var copied = 0
    private(set) var receipt = ""
    @ObservationIgnored private var reads = LatestRead()
    @ObservationIgnored private weak var model: Model?

    init(model: Model) { self.model = model }

    var chosen: [SpeechBackupPlan.Video] { plan?.videos.filter { !out.contains($0.id) } ?? [] }

    /// Reads it again: Clipper may have transcribed something else since.
    func load() async {
        guard let model else { return }
        let ticket = reads.begin()
        loading = true; failure = ""
        defer { if reads.isCurrent(ticket) { loading = false } }
        do {
            let plan = SpeechBackupPlan(try await model.oneShot("speech_backup_plan", ["archive": .string(model.archive)]))
            guard reads.isCurrent(ticket) else { return }
            self.plan = plan
            out.formIntersection(plan.videos.map(\.id))
        } catch is CancellationError {
        } catch { if reads.isCurrent(ticket) { failure = error.localizedDescription } }
    }

    func start() { copied = 0; receipt = ""; out = []; open = [] }

    func text(_ version: SpeechBackupPlan.Version) async throws -> [SpeechBackupLine] {
        guard let model else { return [] }
        let answer = try await model.oneShot("speech_backup_text", ["version": .string(version.id)])
        return answer["lines"].array.map { SpeechBackupLine(id: Int($0["line"].double), start: $0["start"].double, text: $0["text"].string) }
    }

    func copy() {
        guard let model, let plan, !chosen.isEmpty else { return }
        var params = plan.params(without: out)
        let videos = chosen.count
        model.operation(String(localized: "Respaldando transcripciones"), scope: .library) {
            let id = newProgressID()
            params["progress_id"] = .string(id)
            model.watchAction("speech-backup", id)
            self.copied = 0; self.receipt = ""
            let failed: Error?
            do {
                let result = try await model.client!.call("speech_backup", params)
                self.copied = videos
                self.receipt = ".ncreator/receipts/data-\(result["receipt_id"].string).json"
                failed = nil
            } catch { failed = error }
            model.runningAction = ""; model.stopAction(.action)
            // What was verified before a pause is no longer offered, nor counted as missing.
            await self.load()
            await model.speech.index(asked: true, searching: model.speech.loaded)
            if let failed { throw failed }
            model.message = String(localized: "Transcripciones respaldadas y verificadas en \(plan.archive)")
        }
    }
}

struct SpeechBackupLine: Identifiable, Equatable {
    let id: Int
    let start: Double
    let text: String
}

extension Model {
    static let speechBackupItem = "speech-backup"

    /// One row for everything that is only on this Mac, or none.
    var speechBackupItems: [SaveAllItem] {
        let count = speech.unsaved
        guard count > 0 else { return [] }
        return [SaveAllItem(id: Self.speechBackupItem,
                            title: count == 1 ? String(localized: "1 transcripción sin respaldo") : String(localized: "Transcripciones de \(count) videos sin respaldo"),
                            detail: String(localized: "Sólo están en esta Mac"), action: .transcripts(count))]
    }

    /// Inicio: whether there is something new to back up. Clipper is asked at most once an hour.
    func checkSpeechBackup() async {
        guard client != nil else { return }
        await speech.index(every: .seconds(3600), searching: false)
    }

    func openSpeechBackup() {
        changeMode?(.full)
        if runningAction != "speech-backup" { speechBackup.start() }
        showSpeechBackup = true
    }
}

struct SpeechBackupSheet: View {
    @Environment(\.creatorPalette) private var palette
    @Environment(\.closeSheet) private var closeSheet
    @Bindable var model: Model
    @Bindable private var store: SpeechBackupStore
    @State private var reading: String?

    init(model: Model) {
        _model = Bindable(model)
        _store = Bindable(model.speechBackup)
    }

    private var copying: Bool { model.runningAction == "speech-backup" }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            PageHeader(title: "Respaldar transcripciones", subtitle: "Lo que Clipper transcribió y sólo está en esta Mac. Se copia; no se borra nada.") {
                if store.loading && store.plan != nil { ProgressView().controlSize(.small) }
                if let plan = store.plan { disk(plan) }
            }
            Group {
                if copying {
                    ActionProgressScreen(model.actionSnapshot(.action), title: "Respaldando transcripciones",
                                         note: "Cada archivo se vuelve a leer en el respaldo. Puedes pausar: lo copiado se conserva y al volver sigues con lo que falte.")
                } else { content }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            footer
        }
        .padding(20).frame(width: 660, height: 580)
        .task { if !copying { await store.load() } }
    }

    private func disk(_ plan: SpeechBackupPlan) -> some View {
        Label {
            if let free = plan.free { Text("\(plan.archive) · \(bytesLabel(free)) libres") }
            else { Text("Conecta \(plan.archive)") }
        } icon: { Image(systemName: plan.online ? "externaldrive" : "externaldrive.badge.xmark") }
            .font(.callout).foregroundStyle(plan.online ? AnyShapeStyle(.secondary) : AnyShapeStyle(palette.warning)).lineLimit(1)
    }

    @ViewBuilder private var content: some View {
        if !store.failure.isEmpty {
            Nu9veEmptyState(LocalizedStringKey(store.failure), systemImage: "exclamationmark.triangle",
                            action: Nu9veInlineAction("Volver a intentar") { Task { await store.load() } })
                .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else if let plan = store.plan {
            if plan.videos.isEmpty {
                VStack(spacing: 8) {
                    Nu9veEmptyState("Todo lo transcrito con algo dicho ya está en tu respaldo.", systemImage: "checkmark.seal")
                    if !store.receipt.isEmpty { ReceiptLink(model: model, volume: plan.archiveID, path: store.receipt) }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else { list(plan) }
        } else {
            VStack(spacing: 8) {
                ProgressView().controlSize(.small)
                Text("Leyendo lo que transcribió Clipper…").font(.callout).foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }

    private func list(_ plan: SpeechBackupPlan) -> some View {
        let sections = plan.sections
        let linked = plan.videos.filter(\.linked), loose = plan.videos.filter { !$0.linked }
        return ScrollView {
            LazyVStack(alignment: .leading, spacing: 2) {
                if !linked.isEmpty {
                    group("Con ficha", "El video está en tu catálogo.", linked)
                    ForEach(sections.filter(\.linked)) { section in
                        header(section)
                        if store.open.contains(section.id) { ForEach(section.videos) { row($0) } }
                    }
                }
                if let section = sections.first(where: { !$0.linked }) {
                    group("Sin ficha", "nüün no conoce el video. Quedan a salvo, y saldrán en Lo dicho cuando lo respaldes.", loose)
                        .padding(.top, linked.isEmpty ? 0 : 10)
                    header(section)
                    if store.open.contains(section.id) { ForEach(section.videos) { row($0) } }
                }
                if plan.silent > 0 {
                    Label(plan.silent == 1 ? "1 transcripción donde nadie habla queda fuera." : "\(plan.silent) transcripciones donde nadie habla quedan fuera.", systemImage: "info.circle")
                        .font(.caption).foregroundStyle(.secondary).padding(.top, 10)
                }
            }
            .padding(.trailing, 6)
        }
        .modifier(Panel(padding: 10))
    }

    private func toggle(_ video: SpeechBackupPlan.Video) -> Binding<Bool> {
        Binding(get: { !store.out.contains(video.id) },
                set: { if $0 { store.out.remove(video.id) } else { store.out.insert(video.id) } })
    }
    /// One per video, so a group with some taken out shows as mixed instead of off.
    private func toggles(_ videos: [SpeechBackupPlan.Video]) -> [Binding<Bool>] { videos.map(toggle) }

    private func group(_ title: LocalizedStringKey, _ about: LocalizedStringKey, _ videos: [SpeechBackupPlan.Video]) -> some View {
        let totals = SpeechBackupPlan.Totals(videos)
        return HStack(alignment: .firstTextBaseline, spacing: 8) {
            Toggle(sources: toggles(videos), isOn: \.self) {
                VStack(alignment: .leading, spacing: 1) {
                    Text(title).font(.headline)
                    Text(about).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
            }
            .toggleStyle(.checkbox)
            Spacer(minLength: 8)
            Text(verbatim: [count(totals.videos), DayText.length(totals.seconds), bytesLabel(totals.bytes)].joined(separator: " · "))
                .font(.caption).monospacedDigit().foregroundStyle(.secondary).lineLimit(1).fixedSize()
        }
        .padding(.vertical, 4)
    }

    /// A month, or everything without a record: closed until it is asked for.
    private func header(_ section: SpeechBackupPlan.Section) -> some View {
        let open = store.open.contains(section.id)
        let left = section.videos.filter { store.out.contains($0.id) }.count
        return HStack(spacing: 8) {
            // What has no record is a single section: its group already has the checkbox.
            if section.linked {
                Toggle(sources: toggles(section.videos), isOn: \.self) { EmptyView() }.toggleStyle(.checkbox).labelsHidden()
                    .accessibilityLabel(Text(verbatim: name(section)))
            }
            Button { if open { store.open.remove(section.id) } else { store.open.insert(section.id) } } label: {
                HStack(spacing: 6) {
                    Image(systemName: open ? "chevron.down" : "chevron.right").font(.caption).foregroundStyle(.secondary).frame(width: 12)
                    Text(verbatim: name(section))
                    Spacer(minLength: 8)
                    if left > 0 { Text("\(section.videos.count - left) de \(section.videos.count)").foregroundStyle(palette.accentText) }
                    else { Text(verbatim: count(section.videos.count)).foregroundStyle(.secondary) }
                }
                .font(.callout).monospacedDigit().contentShape(Rectangle())
            }
            .buttonStyle(.plain)
        }
        .padding(.leading, 20).padding(.vertical, 3)
    }
    private func name(_ section: SpeechBackupPlan.Section) -> String {
        guard section.linked else { return String(localized: "Ver los videos") }
        return SpeechTime.month(section.month) ?? String(localized: "Sin fecha")
    }
    private func count(_ videos: Int) -> String { videos == 1 ? String(localized: "1 video") : String(localized: "\(videos) videos") }

    private func row(_ video: SpeechBackupPlan.Video) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Toggle(isOn: toggle(video)) {
                VStack(alignment: .leading, spacing: 1) {
                    HStack(spacing: 6) {
                        Text(verbatim: video.name).lineLimit(1).truncationMode(.middle)
                        if !video.project.isEmpty { Text(verbatim: video.project).font(.caption).foregroundStyle(.secondary).lineLimit(1).layoutPriority(-1) }
                    }
                    if let said = video.latest?.excerpt { Text(verbatim: said).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
                }
            }
            .toggleStyle(.checkbox)
            Spacer(minLength: 8)
            if video.versions.count > 1 {
                Text("\(video.versions.count) versiones").font(.caption).foregroundStyle(.secondary).fixedSize()
                    .help("Se copian todas: cada una es de un motor o de un momento distinto")
            }
            Button("Leer") { reading = video.id }.buttonStyle(.link).font(.callout)
                .popover(isPresented: Binding(get: { reading == video.id }, set: { if !$0 { reading = nil } }), arrowEdge: .trailing) {
                    SpeechBackupReader(store: store, video: video).modifier(CreatorAppearance())
                }
        }
        .padding(.leading, 46).padding(.vertical, 3)
    }

    private var footer: some View {
        let totals = SpeechBackupPlan.Totals(store.chosen)
        return HStack(spacing: 9) {
            Button("Cerrar") { closeSheet() }.keyboardShortcut(.cancelAction)
            Spacer(minLength: 0)
            if copying {
                Button("Pausar") { model.client?.cancel() }
            } else if let plan = store.plan, store.failure.isEmpty, !plan.videos.isEmpty {
                Text(verbatim: [count(totals.videos), String(localized: "\(totals.files) archivos"), bytesLabel(totals.bytes)].joined(separator: " · "))
                    .font(.callout).monospacedDigit().foregroundStyle(.secondary).lineLimit(1)
                Button("Copiar a \(plan.archive)") { store.copy() }
                    .buttonStyle(Nu9veButtonStyle(prominent: true))
                    .disabled(totals.videos == 0 || !plan.online || model.busy || store.loading)
                    .help(!plan.online ? "Conecta el disco de respaldo" : "Copia y verifica cada archivo; no borra nada")
            }
        }
    }
}

/// Everything one video says, by version, to decide without leaving the review.
private struct SpeechBackupReader: View {
    let store: SpeechBackupStore
    let video: SpeechBackupPlan.Video
    @State private var version = ""
    @State private var lines: [SpeechBackupLine] = []
    @State private var failure = ""
    @State private var loading = true

    private var versions: [SpeechBackupPlan.Version] { video.versions.sorted { $0.stored > $1.stored } }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(verbatim: video.name).font(.headline).lineLimit(1).truncationMode(.middle)
            if versions.count > 1 {
                Picker("Versión", selection: $version) {
                    ForEach(versions) { Text(verbatim: label($0)).tag($0.id) }
                }
                .labelsHidden()
            } else if let only = versions.first { Text(verbatim: label(only)).font(.caption).foregroundStyle(.secondary).lineLimit(1) }
            if !failure.isEmpty { Text(verbatim: failure).font(.callout).foregroundStyle(.secondary) }
            else if loading && lines.isEmpty { ProgressView().controlSize(.small).frame(maxWidth: .infinity, maxHeight: .infinity) }
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 4) {
                    ForEach(lines) { line in
                        HStack(alignment: .firstTextBaseline, spacing: 8) {
                            Text(verbatim: SpeechTime.clock(line.start)).font(.caption).monospacedDigit().foregroundStyle(.secondary).frame(width: 46, alignment: .trailing)
                            Text(verbatim: line.text).font(.callout).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .padding(14).frame(width: 420, height: 340)
        .onAppear { version = versions.first?.id ?? "" }
        .task(id: version) {
            guard let chosen = versions.first(where: { $0.id == version }) else { return }
            loading = true; failure = ""
            do {
                let read = try await store.text(chosen)
                guard !Task.isCancelled else { return }
                lines = read
            } catch is CancellationError { return
            } catch { failure = error.localizedDescription; lines = [] }
            loading = false
        }
    }
    private func label(_ version: SpeechBackupPlan.Version) -> String {
        [version.engine, String(localized: "\(version.words) palabras"), DayText.day(version.stored)].joined(separator: " · ")
    }
}
