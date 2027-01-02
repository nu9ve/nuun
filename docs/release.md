# Release gates

Current verdict: **development implementation, not release ready**. Evidence is in [STATUS](STATUS.md). This checklist defines what closes that gap; it does not claim the gates passed.

Último cierre local para aceptación: 2026-10-26.

## Candidate requirements

| Gate | Required evidence |
| --- | --- |
| Final source snapshot | Full Rust workspace (with the frozen golden, `--ignored`), Python utility suite, native tests and focused failure/replay tests pass; known failures documented and resolved. |
| Packaging | Fresh app bundle with the engine and the agent; the wheel is only the utilities CLI (no `media` since F5 g) and works outside checkout. Align package/app/backend versions and record source revision. |
| Protocol | Current exported handoff validates shape and semantics; integer timestamps survive native roundtrip; consumers explicitly report adopted capabilities. |
| Data-loss boundary | Review required destinations, hashes, receipts, identity, same-device detection, symlinks, membership changes, cleanup interruption and concurrent access assumptions. Verification re-reads come from the device, not the OS cache, on every platform the build supports (`nu9ve-volumes::fs::verify_read`: `F_NOCACHE` on macOS, `FILE_FLAG_NO_BUFFERING` on Windows, `posix_fadvise(DONTNEED)` on Linux); a job or receipt that says `verify_cache: "os"` or `"dropped"` is reviewed before its source is released. No testing of destructive paths on unique personal media. |
| Camera and filesystem | Small real Sony/H6/DJI trials, external mount/reconnect and ExFAT/HFS+ behavior. Sony action-required is honest but not a completed automated-camera-cleanup release gate. |
| Catalog durability | Restore/recovery, stable human decisions, project aliases, secondary locations and recovered work ownership survive documented failure/migration scenarios. |
| Native acceptance | Idle CPU/RSS/IO/wakeups, active copy/capture contention, cancel/quit/update, event loss/wake/remount, Accessibility and first-run flows. |
| Distribution | Third-party licenses bundled and opened from About (done in the bundle); the engine, the agent and the app signed correctly; Developer ID, notarization/stapling and Gatekeeper clean-user acceptance. No implicit Homebrew/system-Python/checkout dependency. |

The builder [script](../scripts/build_media_app.py) creates an ad-hoc or identity-signed development app with the Rust engine and the suite agent; since F5 (g) it bundles no Python. It does not notarize the app, implement an updater or certify camera behavior. Its output correctly reports `release_ready: false`.

## The Mac download

```sh
zsh scripts/release.sh --check   # what is missing, without network
zsh scripts/release.sh
```

It builds from a clean commit, whose hash is the build id, signs with Developer ID, notarizes, and leaves `nuun-<version>.dmg`, its `.sha256` and `nuun-<version>-macos.json` in `releases/`, outside git. It never writes over a version and publishes nothing: that is [`nu9ve_release.py`](../vendor/nu9ve-core/scripts/nu9ve_release.py), and only when the user asks. The rules are the [suite's](../vendor/nu9ve-core/docs/practices.md#22-publicar-una-release). The latest one is [0.3.0](https://github.com/nu9ve/nuun/releases/tag/v0.3.0).

- **The app is its own installer** (`native/Nuun/Sources/Nuun/Installer`, on the core's [`Nu9veStage`](../vendor/nu9ve-core/swift/README.md#nu9vestage-instalarse-desde-el-disco)). The disk carries only `nuun.app`; opened from there it shows the platform board of the Windows Setup, with the same art and music, and copies itself to Aplicaciones. It speaks Spanish or English, as the app does; its words are in `NuunInstaller.swift` and `BoardScene.Words`, where a test checks that they fit the flaps. The word «andén» is part of the drawing. With sound and motion on, Open uses the playback position of the existing fanfare. In Modern the flaps turn blank and steel shutters close. In Poster the sun follows the rails and the inks sweep the window away. If the effects are replaced, check the clicks and the 1.50 s chord in `BoardExit.swift` against the trimmed `open` slot. It replaces the installed copy, also one with a former name, and never closes an open nüün: it may be copying, so it waits. `NUUN_INSTALLER=demo` shows it without installing, and an absolute path installs there. With an absolute destination, click Open and verify the installed app reaches Home. The core launches it with `--no-install` even when macOS carries the destination over to the new process.
- **Switching languages.** The ES/EN switch between the destination and the percentage changes the page, the mechanical signs and the waiting message. It preserves progress, the selected style and the music. The choice applies only to the installer.
- **To see the pages without opening it:** `NUUN_INSTALLER_PICTURES=<folder> swift test --package-path native/Nuun --filter InstallerTests`. `NUUN_WRITE_WINDOW=1` draws the window of the disk again (`native/Nuun/packaging/window`).
- **A disk to try, without Apple:** `nu9ve_dmg.py <nuun.app> <out.dmg> --window native/Nuun/packaging/window`, from the pinned core.
- **Third-party licenses:** `ThirdParty.txt`, written by the core's `nu9ve_notices.py` from the engine's crates and the Rust standard library. The build stops if one has no license.
- **Rust is the pinned one** (`engine/rust-toolchain.toml`), whatever `cargo` comes first on `PATH`, and the binaries do not name the folder of whoever compiled them.

## Release record

Create a short dated record only for a real candidate: source revision, package/app versions, runtime/license source, build command, hashes/signing results, test commands/results, physical devices/firmware/filesystems, remaining limitations and recovery instructions. Keep credentials and personal paths out of the public record.

A distributable artifact must be rebuilt after final source changes. The session's development bundles in `dist/` are snapshots; an engine built from a dirty checkout can make a smoke test non-reproducible. Do not treat those bundles as the deliverable to install broadly.

## Operational limits to make explicit

- Advisory application locking and tree-relative IO do not make a concurrently modified filesystem an immutable snapshot; cameras/other writers must not mutate a source being ingested.
- Destination verification proves bytes read back in that run, not indefinite storage health or an absolute power-loss guarantee.
- Exact cloned filesystem identity and hardware bridges can limit identity strength. Fail closed when identity is unavailable; do not replace it with a display label.
- Existing archive/finals, Final Cut libraries and active Clipper queues need their own dependency/lease policies. Do not infer cleanup permission from lack of a known lease.
- Windows/Linux support, multi-host catalogs and remote mutation endpoints are separate deliveries.
