import AppKit
import SwiftUI

// The suite's slider takes the keyboard when it is pressed; the system's never did. Left there, a note half written in
// Inicio would lose its keys, and an arrow pressed later would change a light. So a slider used with the mouse gives the
// keyboard back when it is let go. Reached with Tab, it keeps the arrows until it is left.

extension View {
    /// For a `Nu9veSlider`.
    func givesKeyboardBack() -> some View { modifier(GivesKeyboardBack()) }
}

private struct GivesKeyboardBack: ViewModifier {
    @FocusState private var focused: Bool
    @State private var home: KeyboardHome?

    func body(content: Content) -> some View {
        content.focused($focused).background {
            EventCatcher([.leftMouseDown, .leftMouseUp]) { event, view in
                if event.type == .leftMouseDown {
                    let inside = view.bounds.contains(view.convert(event.locationInWindow, from: nil))
                    home = inside && !focused ? view.window.map(KeyboardHome.init) : nil
                } else if let before = home {
                    home = nil
                    // Once the slider has had the release.
                    DispatchQueue.main.async {
                        guard focused, let window = view.window else { return }
                        let slider = window.firstResponder
                        before.restore()
                        // Only when nothing else took it: SwiftUI lets go later, and would leave the note without it again.
                        if window.firstResponder === slider { focused = false }
                    }
                }
                return false
            }
            .accessibilityHidden(true)
        }
    }
}

/// Who had the keyboard in a window, to give it back as it was.
@MainActor struct KeyboardHome {
    private weak var window: NSWindow?
    private weak var view: NSView?
    /// Of a text field: focused again it would select everything, and the next key would erase it.
    private var selection: NSRange?

    init(_ window: NSWindow) {
        self.window = window
        if let editor = window.firstResponder as? NSTextView, editor.isFieldEditor {
            view = editor.delegate as? NSView
            selection = editor.selectedRange()
        } else {
            view = window.firstResponder as? NSView
        }
    }

    func restore() {
        guard let window else { return }
        guard let view, view.window === window, !view.isHiddenOrHasHiddenAncestor else { window.makeFirstResponder(nil); return }
        window.makeFirstResponder(view)
        if let selection, let editor = (view as? NSTextField)?.currentEditor() {
            let length = (editor.string as NSString).length
            let start = min(selection.location, length)
            editor.selectedRange = NSRange(location: start, length: min(selection.length, length - start))
        }
    }
}
