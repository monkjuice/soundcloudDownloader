# soundcloudDownloder wiki — index

The catalog of this wiki: every page, grouped by type, one line each (`- [Title](path) — summary`). Conventions:
[SCHEMA.md](SCHEMA.md). History: [log.md](log.md).

## Overview

- [Overview](overview.md) — soundcloudDownloder at a glance: a dependency-free SwiftUI macOS app that saves SoundCloud tracks and playlists in the best quality SoundCloud streams.

## Components

- [SoundCloud client](pages/soundcloud-client.md) — Anonymous access to api-v2.soundcloud.com with the scraped public web client_id; resolves links, loads playlist tracks and gets signed stream URLs.
- [Download pipeline](pages/download-pipeline.md) — How TrackDownloader turns one track into a tagged file. It skips existing files, falls back to the next stream, downloads HLS or a single file, remuxes or tags, and moves the file into place atomically.
- [Download queue and UI](pages/download-queue-and-ui.md) — The single-window SwiftUI front end and DownloadQueue. Links are looked up one at a time, three tracks download at once, the user can Stop, Retry Failed or Clear Finished, and all state changes happen on the main thread.

## Concepts

## Decisions

- [Build with build.sh, not an Xcode project](pages/build-with-build-script.md) — build.sh builds the app with plain swiftc, lipo and an ad-hoc signature, without an .xcodeproj. Package.swift exists only for swift test and for opening the code in Xcode.
- [Stream quality ranking](pages/stream-quality-ranking.md) — StreamSelector ranks SoundCloud streams by kbps × codec weight and prefers progressive over HLS on ties. It skips abr, preview and DRM streams and never re-encodes. Original and Go+ quality need a login, so they are not used.

## Guides

- [Build, run and test](pages/build-run-test.md) — How to build the app with build.sh, run the unit and live tests, and what the CI workflow produces. Also covers the LF and exec-bit requirements for build.sh.

## Conventions

- [Swift 5.5 / macOS 12 compatibility](pages/swift-5-5-compatibility.md) — The code must compile with Swift 5.5/5.6 and the macOS 12 SDK, because Xcode/CLT 13.x is the newest toolchain on macOS 12.1. CI catches newer APIs but not newer Swift syntax.

## Gotchas

- [SoundCloud API quirks](pages/soundcloud-api-quirks.md) — api-v2 behaviour the code depends on. Resolve needs strictly normalized URLs, playlists embed only 5 full tracks, private transcoding URLs are already signed, and tracks offer only a few presets.

## Sources

## Analyses
