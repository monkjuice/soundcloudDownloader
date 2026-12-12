---
title: Overview
type: overview
summary: "soundcloudDownloder at a glance: two dependency-free apps, a SwiftUI macOS app and its C# / WinForms Windows port, that save SoundCloud tracks and playlists in the best quality SoundCloud streams, as DJ-ready AIFF by default."
tags: [overview]
sources: []
updated: 2026-12-12
---

# soundcloudDownloder

## What it does

`SoundCloud Downloader.app` is a native SwiftUI app for macOS 12+. The user pastes track, playlist, private (`s-…`) or
`on.soundcloud.com` links, picks a folder (default `~/Music/SoundCloud`) and clicks **Download**. Each track is
saved as `Artist - Title.aiff` (default, for rekordbox and CDJs: the user DJs) or "as streamed" (`.m4a`/`.mp3`),
and tagged with title, artist, album (the playlist title) and cover art. The audio is the best stream SoundCloud
serves, never re-encoded lossily ([AIFF output format](pages/aiff-output-format.md)). Signed out, that is AAC
160 kbps at best, a SoundCloud limit. With the optional sign-in it is HQ AAC 256 kbps where the account and the
track have it. Rows link to the uploader's buy page for better files. Current version: 1.2 (`Resources/Info.plist`).

Since 2026-12-12 there is also a **Windows version** in `windows/`: a C# / .NET 8 WinForms port of the Swift
sources with the same features, shipped as one self-contained `SoundCloud Downloader.exe`
([Windows app](pages/windows-app.md), [why C#](pages/windows-port-in-csharp.md)). **Keep the two in sync**: a
behaviour change in `Sources/` must be mirrored in `windows/`, and the other way round. One difference can't be
ported: Windows' decoders clip overshooting peaks before the limiter sees them
([Windows decoders clamp at full scale](pages/windows-decoders-clamp-at-full-scale.md)).

Hard requirements from the user: no Python, no third-party dependencies, a double-clickable app, and no official
API ("just stream and download"). At first that ruled out any login too. Since 2026-12-12 both apps have an
**optional** sign-in instead: the user pastes soundcloud.com's own tokens, and the app gets the HQ streams
([Optional SoundCloud sign-in](pages/optional-soundcloud-sign-in.md)). Original uploads are still not downloaded.
The target machine is a MacBook Air on macOS 12.1, which limits the toolchain to Swift 5.5/5.6.

## Architecture

Pasted text → `LinkParser` → `DownloadQueue` resolves links one at a time through `SoundCloudClient` → one row
per track → 3 parallel workers run `TrackDownloader` → `StreamSelector` picks the stream → HLS segments or a
single file → `AIFFWriter` converts and tags it (or `ID3Writer` / `M4AWriter` tag it as streamed) → atomic move
into the folder.

| Area | Code (`Sources/SoundCloudDownloader/`) | Page |
|---|---|---|
| API access, sign-in | `SoundCloudClient.swift`, `SoundCloudAccount.swift`, `Models.swift`, `LinkParser.swift` | [SoundCloud client](pages/soundcloud-client.md) |
| One track | `TrackDownloader.swift`, `HLS.swift`, `Net.swift`, `AIFFWriter.swift`, `Tagging.swift`, `FileNaming.swift` | [Download pipeline](pages/download-pipeline.md) |
| Peaks above full scale | `PeakLimiter.swift` | [Peak limiter](pages/peak-limiter.md) |
| Stream choice | `StreamSelector.swift` | [Stream quality ranking](pages/stream-quality-ranking.md) |
| Window and queue | `SoundCloudDownloaderApp.swift`, `ContentView.swift`, `SignInView.swift`, `DownloadQueue.swift` | [Download queue and UI](pages/download-queue-and-ui.md) |

The Windows app has the same flow, with C# files of the same names in `windows/SoundCloudDownloader/`; the mapping
is in [Windows app](pages/windows-app.md). API behaviour the code relies on:
[SoundCloud API quirks](pages/soundcloud-api-quirks.md).

## Tech stack

Swift (5.5-compatible), SwiftUI plus AppKit (`NSOpenPanel`, `NSWorkspace`), AVFoundation, `URLSession`, Swift
concurrency (an actor, a task group). No packages. XCTest for tests. Code rules:
[Swift 5.5 / macOS 12 compatibility](pages/swift-5-5-compatibility.md).

Windows: C# on .NET 8, WinForms, Media Foundation through raw COM vtables, `HttpClient`. No packages in the app;
MSTest for tests.

## Build, run and test

`bash build.sh` builds the app with plain `swiftc`, with no Xcode project
([decision](pages/build-with-build-script.md)). `swift test` runs the unit tests. On Windows, `windows\build.ps1`
publishes the `.exe` and `dotnet test windows\SoundCloudDownloader.sln` runs its tests. CI builds both apps on every
push. Details: [Build, run and test](pages/build-run-test.md).

## Where to start reading

1. `DownloadQueue.swift`: the whole flow from pasted text to finished rows.
2. `SoundCloudClient.swift`: how the app talks to SoundCloud, anonymously or with the optional sign-in.
3. `TrackDownloader.swift`: how one track is downloaded, tagged and saved.
