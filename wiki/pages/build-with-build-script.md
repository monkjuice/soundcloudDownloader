---
title: Build with build.sh, not an Xcode project
type: decision
summary: build.sh builds the app with plain swiftc, lipo and an ad-hoc signature, without an .xcodeproj. Package.swift exists only for swift test and for opening the code in Xcode.
tags: [build, tooling, distribution]
sources: []
updated: 2026-11-27
---

# Build with build.sh, not an Xcode project

## Context

The app has to be double-clickable, have no external dependencies, and build on a macOS 12.1 Mac that may have
only the Command Line Tools. The repository is also edited from a Windows checkout, where Xcode isn't available.

## Decision

`build.sh` does the following:

1. Runs `xcrun swiftc -O -whole-module-optimization -parse-as-library` over `Sources/SoundCloudDownloader/*.swift`
   with target `<arch>-apple-macos12.0` (`MIN_MACOS`). It builds one binary per architecture and joins them with
   `lipo`. The default is the host architecture; `--universal` builds arm64 and x86_64.
2. Copies `Resources/Info.plist` into the bundle.
3. Compiles `Scripts/make-icon.swift`, which draws the icon, and converts the result with `iconutil`. This step is
   optional: if it fails, the app keeps the default icon.
4. Runs `xattr -cr` and an ad-hoc `codesign --force --sign -`. Apple Silicon requires a signature.
5. Writes the result to `build/SoundCloud Downloader.app`.

`Package.swift` (tools 5.5, `.macOS(.v12)`) is used only for `swift test` and for `open Package.swift` in Xcode.

## Rejected

- **A hand-written `.xcodeproj`**: fragile to write and keep correct by hand.
- **Shipping only prebuilt binaries**: CI artifacts aren't notarized and arrive quarantined, so the first launch needs
  right-click → Open. CI still publishes a build, but building locally is the recommended path because a locally
  built app opens without any prompt.

## Consequences

- New `.swift` files under `Sources/SoundCloudDownloader/` are picked up by both build paths. Other bundle resources
  are not: `build.sh` has to copy them itself.
- The minimum OS appears in three places: `MIN_MACOS` in `build.sh`, `LSMinimumSystemVersion` in
  `Resources/Info.plist`, and the platform in `Package.swift`. Keep them in sync.

How to run it: [Build, run and test](build-run-test.md).
