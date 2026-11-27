---
title: Download queue and UI
type: component
summary: The single-window SwiftUI front end and DownloadQueue. Links are looked up one at a time, three tracks download at once, the user can Stop, Retry Failed or Clear Finished, and all state changes happen on the main thread.
tags: [ui, swiftui, queue, concurrency]
sources: []
updated: 2026-11-27
---

# Download queue and UI

- `SoundCloudDownloaderApp.swift`: the app holds one `@StateObject DownloadQueue`. It has a single window: the
  New command is removed, and the app quits when the window closes.
- `ContentView.swift`: the window and `TrackRow`.
- `DownloadQueue.swift`: `TrackItem` (one row and its `State`) and `DownloadQueue`.

## UI

- A free-text editor for links. `LinkParser.links` finds and dedupes the soundcloud.com links in it. A link on a
  SoundCloud host the app doesn't handle becomes a failed row instead of being dropped.
- Other controls: folder bar (Change…, Show), "Put each playlist in its own folder", Download (⌘↩), Stop, Retry
  Failed and Clear Finished.
- Settings are kept in `@AppStorage`:
  - `outputFolderPath`, default `~/Music/SoundCloud` (`DownloadQueue.defaultFolder`).
  - `playlistsInSubfolders`, default on. The subfolder is named after the sanitized playlist title.

## Queue

- `add(text:folder:playlistsInSubfolders:)` adds one `.resolving` row per link and resolves the links **one at a
  time**, which keeps the app well under the API rate limit. A playlist row is replaced by one row per track. Tracks
  SoundCloud no longer returns become failed rows.
- `startWorkersIfNeeded` runs a `withTaskGroup` of `maxParallelDownloads = 3` workers. Each worker takes the next
  `.queued` row and runs the [Download pipeline](download-pipeline.md). When the group ends, it restarts itself if
  rows were queued in the meantime.
- **Stop** cancels the lookup tasks and the worker task, and marks queued or resolving rows `.stopped`. Errors caused
  by cancellation become `.stopped`, never `.failed`.
- **Retry Failed** puts failed or stopped rows that already have a track back to `.queued`. Rows whose lookup failed
  are looked up again from their stored `ResolveRequest`.
- A progress update that arrives late never overwrites a finished state: `apply` checks `isActive` first.

## Threading convention

`DownloadQueue` is **not** `@MainActor` as a class. Instead:

- only its async methods (`resolve`, `runWorker`, `download`) are `@MainActor`, and its tasks start as
  `Task { @MainActor in … }`;
- the UI calls the sync actions (`add`, `stop`, `retryFailed`, `clearFinished`) on the main thread;
- progress from background downloads reaches the main thread through `DispatchQueue.main.async`.

The reason: making the whole class `@MainActor` caused Swift 5.5 isolation errors with `@StateObject` and with
`Identifiable`. Any new code that touches the queue's state must also run on the main thread. See
[Swift 5.5 / macOS 12 compatibility](swift-5-5-compatibility.md).
