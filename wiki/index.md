# soundcloudDownloder wiki — index

The catalog of this wiki: every page, grouped by type, one line each (`- [Title](path) — summary`). Conventions:
[SCHEMA.md](SCHEMA.md). History: [log.md](log.md).

## Overview

- [Overview](overview.md) — soundcloudDownloder at a glance: a dependency-free SwiftUI macOS app that saves SoundCloud tracks and playlists in the best quality SoundCloud streams, as DJ-ready AIFF by default.

## Components

- [SoundCloud client](pages/soundcloud-client.md) — Anonymous access to api-v2.soundcloud.com with the scraped public web client_id; resolves links, loads playlist tracks and gets signed stream URLs.
- [Download pipeline](pages/download-pipeline.md) — How TrackDownloader turns one track into a tagged file. It skips files already saved in the chosen format, falls back to the next stream, downloads HLS or a single file, converts to AIFF or remuxes/tags as streamed, and moves the file into place atomically.
- [Peak limiter](pages/peak-limiter.md) — PeakLimiter, the look-ahead brickwall limiter AIFFWriter runs on decoded float audio so overshooting peaks fit 16 bits. Ceiling 0.999, channels linked, 1.5 ms look-ahead, 50 ms release; output stays sample-aligned with the input and is bit-identical when nothing overshoots.
- [Download queue and UI](pages/download-queue-and-ui.md) — The single-window SwiftUI front end and DownloadQueue. Links are looked up one at a time, three tracks download at once in the format chosen when they were added, rows link to the uploader's buy page, and all state changes happen on the main thread.

## Concepts

## Decisions

- [AIFF output format](pages/aiff-output-format.md) — Tracks are saved as 16-bit AIFF with an ID3 chunk by default, because the user DJs with rekordbox and CDJs and reported .m4a not working there; AIFF plays on every CDJ generation. Decoded peaks above full scale go through a look-ahead limiter rather than being clipped or the whole track turned down. "As streamed" keeps the old .m4a/.mp3 output. WAV, ALAC and MP3 320 were rejected.
- [Build with build.sh, not an Xcode project](pages/build-with-build-script.md) — build.sh builds the app with plain swiftc, lipo and an ad-hoc signature, without an .xcodeproj. Package.swift exists only for swift test and for opening the code in Xcode.
- [Stream quality ranking](pages/stream-quality-ranking.md) — StreamSelector ranks SoundCloud streams by kbps × codec weight and prefers progressive over HLS on ties. It skips abr, preview and DRM streams and never re-encodes lossily. The free AAC 160k stream (lowpassed at ~16 kHz) is the ceiling; Original and Go+ quality need a login.

## Guides

- [Build, run and test](pages/build-run-test.md) — How to build the app with build.sh, run the unit and live tests (including AIFF conversion and the peak limiter), what the CI workflow produces, and how to diagnose a failed CI run from its annotations without a GitHub login. Also covers the LF and exec-bit requirements for build.sh.

## Conventions

- [Swift 5.5 / macOS 12 compatibility](pages/swift-5-5-compatibility.md) — The code must compile with Swift 5.5/5.6 and the macOS 12 SDK, because Xcode/CLT 13.x is the newest toolchain on macOS 12.1. CI catches newer APIs but not newer Swift syntax.

## Gotchas

- [SoundCloud API quirks](pages/soundcloud-api-quirks.md) — api-v2 behaviour the code depends on. Resolve needs strictly normalized URLs, playlists embed only 5 full tracks, private transcoding URLs are already signed, tracks offer only a few presets (abr_sq answers 404), and purchase_url is untrusted.

## Sources

## Analyses
