import DiskArbitration
import Foundation

/// Whether what was mounted is a disk image: an app's installer, not a card. macOS marks both as removable, so
/// `volumeIsRemovable` cannot tell them apart, and the engine's own answer (`disk_image`, from diskutil) comes too late
/// for the window that opens first. Disk Arbitration already knows it at the mount: under a millisecond, no reading.
public enum DiskImages {
    public static func holds(_ path: String) -> Bool {
        guard let session = DASessionCreate(nil),
              let disk = DADiskCreateFromVolumePath(nil, session, URL(fileURLWithPath: path) as CFURL),
              let about = DADiskCopyDescription(disk) as? [String: Any] else { return false }
        return isImage(about)
    }
    /// Unknown is not an image: a card is never silenced for lack of an answer.
    static func isImage(_ about: [String: Any]) -> Bool {
        about[kDADiskDescriptionDeviceProtocolKey as String] as? String == "Virtual Interface"
            || about[kDADiskDescriptionDeviceModelKey as String] as? String == "Disk Image"
    }
}
