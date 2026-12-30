import Foundation
import Testing
@testable import NuunCore

/// What macOS says of each one, as read with Disk Arbitration on 2026-12-30.
struct DiskImagesTests {
    @Test func anInstallerIsNotACard() {
        #expect(DiskImages.isImage(["DADeviceProtocol": "Virtual Interface", "DADeviceModel": "Disk Image", "DAMediaRemovable": true]))
        #expect(DiskImages.isImage(["DADeviceModel": "Disk Image"]))
    }
    @Test func cardsAndDisksAreNeverSilenced() {
        #expect(!DiskImages.isImage(["DADeviceProtocol": "Secure Digital", "DADeviceModel": "Built In SDXC Reader", "DAMediaRemovable": true]))
        #expect(!DiskImages.isImage(["DADeviceProtocol": "USB", "DADeviceModel": "Extreme SSD"]))
        #expect(!DiskImages.isImage([:]))
    }
    @Test func aFolderOrTheSystemIsNotAnImage() {
        #expect(!DiskImages.holds("/"))
        #expect(!DiskImages.holds(NSTemporaryDirectory()))
        #expect(!DiskImages.holds("/no/such/volume"))
    }
}
