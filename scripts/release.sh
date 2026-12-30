#!/bin/zsh
# A nüün release for the Mac (vendor/nu9ve-core/docs/practices.md §2.2): builds from a clean commit, signs with
# Developer ID, notarizes, and leaves nuun-<version>.dmg, its .sha256 and nuun-<version>-macos.json in releases/, which
# is outside git. It publishes nothing and never writes over a version.
#   zsh scripts/release.sh --check   # what is missing, without network
#   zsh scripts/release.sh
# Once per Mac: the «Developer ID Application» certificate and the notarytool profile
#   xcrun notarytool store-credentials nu9ve-notary --apple-id … --team-id …
# NUUN_NOTARY_PROFILE and NUUN_SIGNING_IDENTITY choose others.
# Publishing is apart, and only when the user asks for it: vendor/nu9ve-core/scripts/nu9ve_release.py.
set -euo pipefail
cd "${0:A:h:h}"
[[ -z "${1:-}" || "$1" == --check ]] || { print -u2 "Usage: zsh scripts/release.sh [--check]"; exit 64 }
version="$(sed -n "s/^VERSION = '\(.*\)'$/\1/p" scripts/build_media_app.py)"
identity="${NUUN_SIGNING_IDENTITY:-}"
missing=0
need() { print -u2 "Missing: $1"; missing=1 }
[[ -n "$version" ]] || need "VERSION in scripts/build_media_app.py"
[[ -z "$(git status --porcelain)" ]] || need "a commit with every change"
[[ -n "$identity" ]] || security find-identity -v -p codesigning | grep -q "Developer ID Application" || need "a Developer ID Application certificate in the keychain"
[[ ! -e "releases/nuun-$version-macos.json" ]] || need "a new version: $version is already in releases/"
python3 -I vendor/nu9ve-core/scripts/nu9ve_dmg.py --check native/Nuun/packaging/window >/dev/null || need "the window of the disk image"
(( missing == 0 )) || exit 1
[[ "${1:-}" != --check ]] || { print "Ready to make $version."; exit 0 }
app="dist/release-$version-$(git rev-parse --short=12 HEAD)-$(date +%H%M%S)/nuun.app"
python3 scripts/build_media_app.py --output "$app" --release
args=()
[[ -n "$identity" ]] && args=(--identity "$identity")
python3 -I vendor/nu9ve-core/scripts/nu9ve_sign.py release "$app" --product nuun \
    --profile "${NUUN_NOTARY_PROFILE:-nu9ve-notary}" --out releases --window native/Nuun/packaging/window \
    --inner Contents/Resources/backend/nuun-engine --inner Contents/Resources/backend/nu9ve \
    --team-requirement Contents/Resources/backend/nu9ve $args
