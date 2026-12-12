# soundcloudDownloder wiki — index

The catalog of this wiki: every page, grouped by type, one line each (`- [Title](path) — summary`). Conventions:
[SCHEMA.md](SCHEMA.md). History: [log.md](log.md).

## Overview

- [Overview](overview.md) — soundcloudDownloder at a glance: two dependency-free apps, a SwiftUI macOS app and its C# / WinForms Windows port, that save SoundCloud tracks and playlists in the best quality SoundCloud streams, as DJ-ready AIFF by default.

## Components

- [SoundCloud client](pages/soundcloud-client.md) — Access to api-v2.soundcloud.com with the scraped public web client_id, plus the OAuth token of the optional sign-in (SoundCloudAccount), sent to api-v2 only. Resolves links, loads playlist tracks and gets signed stream URLs; holds, renews and stores the sign-in.
- [Download pipeline](pages/download-pipeline.md) — How TrackDownloader turns one track into a tagged file. It skips files already saved in the chosen format, falls back to the next stream, downloads HLS or a single file, converts to AIFF or remuxes/tags as streamed, and moves the file into place atomically.
- [Peak limiter](pages/peak-limiter.md) — PeakLimiter, the look-ahead brickwall limiter AIFFWriter runs on decoded float audio so overshooting peaks fit 16 bits. Ceiling 0.999, channels linked, 1.5 ms look-ahead, 50 ms release; output stays sample-aligned with the input and is bit-identical when nothing overshoots.
- [Download queue and UI](pages/download-queue-and-ui.md) — The single-window SwiftUI front end and DownloadQueue. Links are looked up one at a time, three tracks download at once in the format chosen when they were added, rows link to the uploader's buy page, an Account bar signs in to SoundCloud (optional), and all state changes happen on the main thread.
- [Windows app](pages/windows-app.md) — The Windows version in windows/: a C# / .NET 8 WinForms port of the Swift sources, file by file, published as one self-contained x64 .exe. Media Foundation (called through raw COM vtables) replaces AVFoundation, and its own Mp4Tags writes the .m4a tags. Behaviour changes must be mirrored between Sources/ and windows/.

## Concepts

## Decisions

- [AIFF output format](pages/aiff-output-format.md) — Tracks are saved as 16-bit AIFF with an ID3 chunk by default, because the user DJs with rekordbox and CDJs and reported .m4a not working there; AIFF plays on every CDJ generation. Decoded peaks above full scale go through a look-ahead limiter rather than being clipped or the whole track turned down (on Windows the OS decoders clip them first). "As streamed" keeps the old .m4a/.mp3 output. WAV, ALAC and MP3 320 were rejected.
- [Build with build.sh, not an Xcode project](pages/build-with-build-script.md) — build.sh builds the app with plain swiftc, lipo and an ad-hoc signature, without an .xcodeproj. Package.swift exists only for swift test and for opening the code in Xcode.
- [Optional SoundCloud sign-in](pages/optional-soundcloud-sign-in.md) — Since 2026-12-12 both apps can optionally sign in with soundcloud.com's own web-player tokens, pasted by the user. A refresh token from a private-window session renews itself; an oauth_token alone works for 24 h. Signed in, the apps get HQ AAC 256k. This reverses the earlier no-login stance. The renewal endpoint is still unverified. An embedded login, reading the browser's cookies and sharing the browser's refresh token were rejected.
- [Stream quality ranking](pages/stream-quality-ranking.md) — StreamSelector ranks SoundCloud streams by kbps × codec weight and prefers progressive over HLS on ties. It skips abr, preview and DRM streams and never re-encodes lossily. Signed out, the free AAC 160k stream (lowpassed at ~16 kHz) is the ceiling. With the optional sign-in, HQ AAC 256k ranks first where the account and the track have it. Original files aren't downloaded.
- [Windows port in C# / .NET 8](pages/windows-port-in-csharp.md) — The Windows version is a separate C# / .NET 8 WinForms port with full feature parity, in this repo under windows/, shipped as one self-contained .exe. Swift on Windows, Electron and a shared core were not chosen; SwiftUI and AVFoundation don't exist on Windows. Cost: two codebases to keep in sync.

## Guides

- [Build, run and test](pages/build-run-test.md) — How to build the Mac app with build.sh and the Windows .exe with build.ps1, and run the unit and live tests of both (AIFF conversion, the peak limiter, the sign-in). Covers what the two CI jobs produce, how to diagnose a failed CI run from its annotations without a GitHub login, the keychain prompt after a rebuild, and scripting the Windows app's modal dialogs. Also the LF and exec-bit requirements for build.sh.

## Conventions

- [Swift 5.5 / macOS 12 compatibility](pages/swift-5-5-compatibility.md) — The code must compile with Swift 5.5/5.6 and the macOS 12 SDK, because Xcode/CLT 13.x is the newest toolchain on macOS 12.1. CI catches newer APIs but not newer Swift syntax.

## Gotchas

- [SoundCloud API quirks](pages/soundcloud-api-quirks.md) — api-v2 behaviour the code depends on. Resolve needs strictly normalized URLs, playlists embed only 5 full tracks, private transcoding URLs are already signed, tracks offer only a few presets (abr_sq answers 404), and purchase_url is untrusted.
- [Windows decoders clamp at full scale](pages/windows-decoders-clamp-at-full-scale.md) — Windows' built-in AAC and MP3 decoders clamp their float output to ±1.0, so overshooting peaks are already clipped before the peak limiter sees them. The Windows app can't reproduce the Mac's "peaks limited by N dB"; it counts the samples at full scale and says "N samples clipped by Windows' decoder" instead.

## Sources

## Analyses
