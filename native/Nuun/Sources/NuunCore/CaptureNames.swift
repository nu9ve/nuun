import Foundation

/// How a session of devyat is told apart by its folder. The app was called Stalker until 2026-12-28 and what it saved
/// keeps that name for good, so both are read (engine: `capture_names.rs`).
public enum CaptureNames {
    public static let suffixes = [".devyat", ".stalker"]

    public static func isBundle(_ name: String) -> Bool {
        let name = name.lowercased()
        return suffixes.contains { name.hasSuffix($0) }
    }

    /// The folder's name without the suffix.
    public static func title(_ name: String) -> String {
        isBundle(name) ? (name as NSString).deletingPathExtension : name
    }
}
