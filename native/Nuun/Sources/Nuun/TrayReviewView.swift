import AppKit
import NuMacShell
import SwiftUI
import NuunCore

// «N notas por revisar» (2026-12-26, asked by the user): its own chip in «Poner al día» that opens the Bandeja on the
// notes without a decision, one at a time. Deciding only writes nüün's annotation (`items_annotate`): no note of
// another app changes, nothing is copied, and the batch never waits for it. docs/features/product-flows.md,
// «Revisar notas».

/// What Inicio says of the notes that wait: how many, from where, and since when they count.
struct NotesReview: Equatable {
    var count = 0
    var sources: [(name: String, count: Int)] = []
    var since = ""

    init() {}
    /// From a page read with `toReview`: its rows are exactly the ones that wait.
    @MainActor init(_ page: TrayPage) {
        count = page.toReview
        since = page.reviewSince
        sources = Dictionary(grouping: page.items, by: TrayText.source).map { (name: $0.key, count: $0.value.count) }
            .sorted { $0.count != $1.count ? $0.count > $1.count : $0.name < $1.name }
    }

    static func == (a: NotesReview, b: NotesReview) -> Bool {
        a.count == b.count && a.since == b.since && a.sources.elementsEqual(b.sources) { $0.name == $1.name && $0.count == $1.count }
    }
}

extension Model {
    static let notesCatchupItem = "notes-review"

    /// One row for every note that waits, or none.
    var notesCatchupItems: [SaveAllItem] {
        let count = notesReview.count
        guard count > 0 else { return [] }
        return [SaveAllItem(id: Self.notesCatchupItem,
                            title: count == 1 ? String(localized: "1 nota por revisar") : String(localized: "\(count) notas por revisar"),
                            detail: notesReview.sources.map { "\($0.name) \($0.count)" }.joined(separator: " · "),
                            action: .notes(count))]
    }

    /// Reads what waits. The first time on this Mac it also fixes since when notes count, so one not reviewed never
    /// leaves the list by getting old. An engine that cannot say leaves what was there.
    func refreshNotesReview() async {
        guard let client else { return }
        var filter = TrayFilter()
        filter.toReview = true
        guard let answer = try? await client.call("items_inbox", filter.params) else { return }
        var review = NotesReview(TrayPage(answer))
        if review.since.isEmpty, let started = try? await client.call("items_review_start") { review.since = started["since"].string }
        if notesReview != review { notesReview = review }
    }

    /// While Inicio is open: again when Navi, the agent or coming back to the front say notes may have changed.
    func followNotesReview() async {
        let signal = TrayChangeSignal([(DistributedNotificationCenter.default(), Tray.naviChanged),
                                       (DistributedNotificationCenter.default(), Tray.itemsChanged),
                                       (NotificationCenter.default, NSApplication.didBecomeActiveNotification)])
        defer { signal.stop() }
        await refreshNotesReview()
        for await _ in signal.changes {
            try? await Task.sleep(for: .milliseconds(150))
            guard !Task.isCancelled else { return }
            await refreshNotesReview()
        }
    }

    func openNotesReview() {
        changeMode?(.full)
        open(.items)
        trayReviewing = true
    }
}

/// The review: the list by project or app on the left, and on the right one note with its decision always in view.
struct TrayReviewView: View {
    @Environment(\.creatorPalette) private var palette
    @Bindable var model: Model
    @State private var store: TrayStore
    @State private var projectDraft = ""

    init(model: Model) {
        _model = Bindable(model)
        let store = TrayStore(model: model)
        store.filter.toReview = true
        _store = State(initialValue: store)
    }

    var body: some View {
        let groups = Tray.reviewGroups(store.page.items)
        let ids = groups.flatMap(\.items).map(\.id)
        let current = store.selected ?? groups.first?.items.first
        VStack(alignment: .leading, spacing: 10) {
            PageHeader(title: "Revisar notas", subtitle: "Lo que decidas se guarda en nüün; la nota original no cambia") {
                if store.loading || store.busy { ProgressView().controlSize(.small) }
                if let last = store.decisions.last {
                    Button("Deshacer", systemImage: "arrow.uturn.backward") { Task { await store.undoDecision() } }
                        .disabled(store.busy)
                        .help(Text(verbatim: TrayText.label(last.item)))
                }
                Button("Ver la Bandeja", systemImage: "tray") { model.trayReviewing = false }
            }
            if !store.status.isEmpty {
                Nu9veBanner(.warning, message: store.status) { store.status = "" }
            }
            if let current {
                HStack(alignment: .top, spacing: 12) {
                    ScrollView { list(groups, current: current.id) }
                        .frame(width: 300).frame(maxHeight: .infinity, alignment: .top)
                        .modifier(Panel(padding: 8))
                        .fixedSize(horizontal: true, vertical: false)
                    VStack(alignment: .leading, spacing: 12) {
                        ScrollView { note(current, position: (ids.firstIndex(of: current.id) ?? 0) + 1, of: ids.count) }
                            .frame(maxHeight: .infinity, alignment: .top)
                        Divider()
                        decision(current, next: Tray.following(current.id, in: ids))
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                    .modifier(Panel())
                }
                .frame(maxHeight: .infinity, alignment: .top)
                .onChange(of: current.id, initial: true) { projectDraft = current.project }
            } else if store.loaded {
                finished
            } else {
                Spacer()
            }
        }
        .padding(.horizontal, 20).padding(.top, 14).padding(.bottom, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .task { await store.load() }
        .task { await store.follow() }
    }

    private func list(_ groups: [Tray.ReviewGroup], current: String) -> some View {
        LazyVStack(alignment: .leading, spacing: 10) {
            ForEach(groups) { group in
                VStack(alignment: .leading, spacing: 2) {
                    Label { Text(verbatim: "\(group.title) · \(group.items.count)") } icon: {
                        Image(systemName: group.project ? "folder" : "square.stack")
                    }
                    .font(.caption.weight(.semibold)).foregroundStyle(.secondary).lineLimit(1)
                    .padding(.horizontal, 6)
                    ForEach(group.items) { item in
                        Button { store.selectedID = item.id } label: {
                            TrayRow(item: item, selected: item.id == current).contentShape(Rectangle())
                        }
                        .buttonStyle(.plain)
                        .accessibilityAddTraits(item.id == current ? .isSelected : [])
                    }
                }
            }
        }
    }

    private func note(_ item: TrayItem, position: Int, of count: Int) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 6) {
                Image(systemName: item.symbol)
                Text(verbatim: TrayText.origin(item)).lineLimit(1)
                Spacer(minLength: 8)
                Text("\(position) de \(count)").monospacedDigit()
            }
            .font(.callout).foregroundStyle(.secondary)
            if !item.title.isEmpty || item.text.isEmpty {
                Text(verbatim: TrayText.label(item)).font(.title3.weight(.semibold)).textSelection(.enabled)
            }
            if item.voice || !item.audioPath.isEmpty {
                AudioClipView(path: item.audioPath, duration: item.duration)
            }
            if !item.text.isEmpty {
                Text(verbatim: item.text).font(.title3).textSelection(.enabled).fixedSize(horizontal: false, vertical: true)
            }
            ForEach(item.urls, id: \.self) { url in
                Button { LinkOpening.open(url) { store.status = $0 } } label: {
                    Label(url, systemImage: "arrow.up.right").lineLimit(1).truncationMode(.middle)
                }
                .buttonStyle(.link).font(.callout).help(url)
            }
            if !item.shownTags.isEmpty {
                Text(verbatim: item.shownTags.map { "#\($0)" }.joined(separator: "  ")).font(.caption).foregroundStyle(.secondary)
            }
        }
        .frame(maxWidth: 720, alignment: .leading)
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func decision(_ item: TrayItem, next: String?) -> some View {
        let project = projectDraft.trimmingCharacters(in: .whitespacesAndNewlines)
        func decide(_ set: [String: JSONValue]) { Task { await store.decide(item, set, next: next) } }
        func assign(_ name: String) {
            let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !name.isEmpty else { return }
            decide(["project": .string(String(name.prefix(128)))])
        }
        return VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .top, spacing: 8) {
                // One click on a project assigns it, as in the devyat rows.
                ProjectPicker(model: model, text: $projectDraft, placeholder: "Proyecto", chips: 0, onPick: assign) { assign(project) }
                    .frame(maxWidth: 340)
                Button("Asignar proyecto", systemImage: "folder") { assign(project) }.disabled(project.isEmpty)
            }
            HStack(spacing: 8) {
                Button("Revisada", systemImage: "eye") { decide(["review": .string("kept")]) }
                    .buttonStyle(Nu9veButtonStyle(prominent: true))
                    .keyboardShortcut(.return, modifiers: .command)
                    .help("La conservas como está y deja de salir por revisar (⌘↩)")
                Button("Hecha", systemImage: "checkmark") { decide(["done": .bool(true)]) }
                    .help("Ya la resolviste: se oculta en todas las apps")
                Button("Descartar", systemImage: "xmark") { decide(["review": .string("discarded")]) }
                    .help("Se oculta sin borrarse")
                Spacer(minLength: 8)
                Button("Después", systemImage: "arrow.right") { store.selectedID = next }
                    .disabled(next == nil)
                    .help("Pasa a la siguiente y deja ésta por revisar")
            }
        }
        .disabled(store.busy)
    }

    private var finished: some View {
        VStack(spacing: 10) {
            Nu9veEmptyState("Nada por revisar", systemImage: "checkmark.circle")
            if !store.page.reviewSince.isEmpty {
                Text("Cuentan las notas desde el \(Timestamps.label(store.page.reviewSince)); las anteriores siguen en la Bandeja.")
                    .font(.callout).foregroundStyle(.secondary).multilineTextAlignment(.center)
            }
            Button("Volver a Inicio", systemImage: "arrow.left") { model.route = .home }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
