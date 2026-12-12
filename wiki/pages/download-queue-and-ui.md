---
title: Download queue and UI
type: component
summary: The single-window SwiftUI front end and DownloadQueue. Links are looked up one at a time, three tracks download at once in the format chosen when they were added, rows link to the uploader's buy page, an Account bar signs in to SoundCloud (optional), and all state changes happen on the main thread.
tags: [ui, swiftui, queue, concurrency, aiff, windows, sign-in]
sources: []
updated: 2026-12-12
---

# Download queue and UI

- `SoundCloudDownloaderApp.swift`: the app holds one `@StateObject DownloadQueue(accountStore: KeychainAccountStore())`.
  It has a single window: the New command is removed, and the app quits when the window closes.
- `ContentView.swift`: the window and `TrackRow`. `SignInView.swift`: the sign-in sheet.
- `DownloadQueue.swift`: `TrackItem` (one row and its `State`) and `DownloadQueue`.

## UI

- A free-text editor for links. `LinkParser.links` finds and dedupes the soundcloud.com links in it. A link on a
  SoundCloud host the app doesn't handle becomes a failed row instead of being dropped.
- Other controls: folder bar (Change…, Show), a "Save as:" picker, "Put each playlist in its own folder",
  Download (⌘↩), Stop, Retry Failed and Clear Finished.
- Settings are kept in `@AppStorage`:
  - `outputFolderPath`, default `~/Music/SoundCloud` (`DownloadQueue.defaultFolder`).
  - `playlistsInSubfolders`, default on. The subfolder is named after the sanitized playlist title.
  - `outputFormat`, default `.aiff` ([AIFF output format](aiff-output-format.md)).
- A track row shows a link icon when the uploader set a buy / free-download page (`SCTrack.purchasePageURL`, from
  `purchase_url`). That page is the realistic way to a better file than the stream. Only `http`/`https` URLs are
  accepted, because the value is uploader-controlled.
- The account bar (`accountBar`) shows `AccountStatus.summary`, with Sign In… (opens the `SignInView` sheet) or Sign
  Out (asks for confirmation in an `.alert`). Behind it: [Optional SoundCloud sign-in](optional-soundcloud-sign-in.md).
- With an empty list, the footer points to the link icon. Its first sentence says free streams top out at AAC 160
  kbps or, when signed in, that tracks with an HQ stream download in AAC 256 kbps.

## Queue

- `add(text:folder:playlistsInSubfolders:format:)` adds one `.resolving` row per link and resolves the links **one
  at a time**, which keeps the app well under the API rate limit. A playlist row is replaced by one row per track.
  Tracks SoundCloud no longer returns become failed rows.
- The output format is captured per row (`ResolveRequest.outputFormat`, then `TrackItem.outputFormat`), like the
  folder. Changing the picker affects only links added afterwards, and Retry Failed keeps the row's original format.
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
- progress from background downloads reaches the main thread through `DispatchQueue.main.async`;
- so does the sign-in status. The `SoundCloudAccount` actor calls `onChange` on its own executor, and
  `DispatchQueue.main.async` sets the `@Published accountStatus`. `init(accountStore:)` creates the actor before
  `self` exists, so the closure reaches the queue through a `WeakQueueReference`, which is set at the end of `init`
  and doesn't keep the queue alive. The first value is the actor's `initialStatus`. A nil store means always signed
  out.

The reason: making the whole class `@MainActor` caused Swift 5.5 isolation errors with `@StateObject` and with
`Identifiable`. Any new code that touches the queue's state must also run on the main thread. See
[Swift 5.5 / macOS 12 compatibility](swift-5-5-compatibility.md).

The Windows app has the same queue and UI in `DownloadQueue.cs`, `MainForm.cs` and `TrackListView.cs`; changes here
must be mirrored there ([Windows app](windows-app.md)).
