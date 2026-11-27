#!/bin/bash
# Builds "SoundCloud Downloader.app" into ./build using only Apple's command line tools
# (no Xcode project, no package downloads). Install the tools once with:  xcode-select --install
#
#   ./build.sh               build for this Mac
#   ./build.sh --universal   build one app that runs on both Apple Silicon and Intel Macs
set -euo pipefail
cd "$(dirname "$0")"

APP_NAME="SoundCloud Downloader"
EXECUTABLE="SoundCloudDownloader"
MIN_MACOS="12.0"
BUILD_DIR="build"
APP="$BUILD_DIR/$APP_NAME.app"

ARCHS="$(uname -m)"
for arg in "$@"; do
  case "$arg" in
    --universal) ARCHS="arm64 x86_64" ;;
    *) echo "Unknown option: $arg" >&2; exit 2 ;;
  esac
done

if ! xcrun --find swiftc >/dev/null 2>&1; then
  echo "The Swift compiler isn't installed. Run this once, then try again:" >&2
  echo "  xcode-select --install" >&2
  exit 1
fi

SDK="$(xcrun --sdk macosx --show-sdk-path)"
rm -rf "$APP" "$BUILD_DIR/obj"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$BUILD_DIR/obj"

BINARIES=()
for arch in $ARCHS; do
  echo "Compiling for $arch..."
  xcrun swiftc -O -whole-module-optimization -parse-as-library \
    -sdk "$SDK" -target "$arch-apple-macos$MIN_MACOS" \
    -module-name "$EXECUTABLE" \
    Sources/SoundCloudDownloader/*.swift \
    -o "$BUILD_DIR/obj/$EXECUTABLE-$arch"
  BINARIES+=("$BUILD_DIR/obj/$EXECUTABLE-$arch")
done
lipo -create "${BINARIES[@]}" -output "$APP/Contents/MacOS/$EXECUTABLE"
cp -X Resources/Info.plist "$APP/Contents/Info.plist"

# The icon is drawn by a small Swift program; the app works without it if that step fails.
if xcrun swiftc -sdk "$SDK" Scripts/make-icon.swift -o "$BUILD_DIR/obj/make-icon" \
  && "$BUILD_DIR/obj/make-icon" "$BUILD_DIR/obj/AppIcon.iconset" \
  && iconutil -c icns "$BUILD_DIR/obj/AppIcon.iconset" -o "$APP/Contents/Resources/AppIcon.icns"; then
  :
else
  echo "Note: couldn't create the app icon; the app uses the default icon." >&2
fi

# Files from a downloaded ZIP carry a quarantine flag; the app is built here, so drop any that came along.
xattr -cr "$APP"
# An ad-hoc signature is required for Apple Silicon and lets macOS remember the app's permissions.
codesign --force --sign - "$APP"

echo
echo "Done: $APP"
echo "Double-click it, or drag it into your Applications folder."
