#!/bin/zsh
set -eu
cd "${0:A:h}"
architectures=("$(uname -m)")
run=false
for arg in "$@"; do
    case "$arg" in
        --universal) architectures=(arm64 x86_64) ;;
        --run) run=true ;;
        *) print -u2 "Unknown option: $arg"; exit 2 ;;
    esac
done

./fetch-speech.sh "${architectures[@]}"

build_dir="$(mktemp -d)"
trap 'rm -rf "$build_dir"' EXIT
compiles=()
for arch in "${architectures[@]}"; do
    # Dead stripping leaves out the parts of the speech library Parra doesn't call.
    xcrun swiftc -module-cache-path "${TMPDIR:-/tmp}/parra-swift-modules-$arch" \
        -target "$arch-apple-macosx11.0" -O Sources/*.swift -Xlinker -dead_strip \
        -import-objc-header Speech/tinyasr/include/tinyasr.h "Speech/tinyasr/libtinyasr-$arch.a" \
        -o "$build_dir/Parra-$arch" &
    compiles+=($!)
done
for compile in "${compiles[@]}"; do wait "$compile"; done

mkdir -p Parra.app/Contents/MacOS Parra.app/Contents/Resources
cp Info.plist Parra.app/Contents/Info.plist
if [[ -n "${PARRA_RELEASE_BUILD:-}" ]]; then
    plist=Parra.app/Contents/Info.plist
    /usr/libexec/PlistBuddy -c "Set :CFBundleVersion $PARRA_RELEASE_BUILD" "$plist"
    /usr/libexec/PlistBuddy -c "Add :ParraReleaseBuild string $PARRA_RELEASE_BUILD" "$plist"
    /usr/libexec/PlistBuddy -c "Add :ParraGitHubRepository string $PARRA_RELEASE_REPOSITORY" "$plist"
fi
cp Resources/Parra.icns Resources/MenuBarMic.png Resources/ThirdPartyNotices.txt Parra.app/Contents/Resources/
cp Speech/en.tzf.gz Speech/silero_vad.onnx.gz Parra.app/Contents/Resources/
cp Speech/tinyasr/LICENSE Parra.app/Contents/Resources/TinyASR-LICENSE.txt
xcrun lipo -create "$build_dir"/Parra-* -output Parra.app/Contents/MacOS/Parra
# Drop local symbols; they only help debuggers and add about a third to the binary.
xcrun strip -x Parra.app/Contents/MacOS/Parra
# Sign with a stable identity when there is one, so macOS keeps Parra's permissions across builds.
# make-signing-certificate.sh creates it. Without one, the build is ad hoc signed.
identity="${PARRA_SIGN_IDENTITY:-}"
if [[ -z "$identity" ]]; then
    identity="$(security find-certificate -c "Parra Self-Signed" -Z 2>/dev/null | awk '/SHA-1 hash:/ { print $3; exit }')"
fi
if [[ -z "$identity" ]]; then
    print -u2 "No Parra signing certificate; signing ad hoc. macOS will ask for permissions again after updating."
fi
sign_args=(--force --sign "${identity:--}")
if [[ -n "${PARRA_NOTARY_PROFILE:-}" ]]; then
    sign_args+=(--timestamp --options runtime)
fi
codesign "${sign_args[@]}" Parra.app
codesign --verify --strict Parra.app
if $run; then
    open Parra.app
fi
