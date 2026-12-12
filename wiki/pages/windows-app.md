---
title: Windows app
type: component
summary: "The Windows version in windows/: a C# / .NET 8 WinForms port of the Swift sources, file by file, published as one self-contained x64 .exe. Media Foundation (called through raw COM vtables) replaces AVFoundation, and its own Mp4Tags writes the .m4a tags. Behaviour changes must be mirrored between Sources/ and windows/."
tags: [windows, csharp, dotnet, winforms, media-foundation, port, sign-in]
sources: []
updated: 2026-12-12
---

# Windows app

Added 2026-12-12. Why C# / WinForms: [Windows port in C# / .NET 8](windows-port-in-csharp.md).

## Layout

- `windows/SoundCloudDownloader/`: the app. `net8.0-windows`, WinForms, `Nullable`, `TreatWarningsAsErrors`,
  `AllowUnsafeBlocks` (for the COM function pointers). **No NuGet packages.** `Version` 1.2.0 in the `.csproj`
  matches the Mac app's 1.2 (`CFBundleShortVersionString` in `Resources/Info.plist`).
- `windows/SoundCloudDownloader.Tests/`: MSTest 3.1.1 and `Microsoft.NET.Test.Sdk` 17.8.0 (test-only packages). It
  links the Mac fixtures from `Tests/SoundCloudDownloaderTests/Fixtures/` instead of copying them. `InternalsVisibleTo`
  gives the tests access to the app's internals.
- `windows/SoundCloudDownloader.sln` and `windows/build.ps1`.

Build, test and CI: [Build, run and test](build-run-test.md#windows-app).

## Port of the Swift sources

These files in `Sources/SoundCloudDownloader/` have a C# counterpart in `windows/SoundCloudDownloader/` with the same
name (in C# casing) and role: `SoundCloudClient`, `Models`, `LinkParser`, `TextMatch`, `StreamSelector`, `Hls`, `Net`,
`TrackDownloader`, `AiffWriter`, `PeakLimiter` (an exact port), `Tagging` (ID3v2.3 writer and `M4aWriter`),
`FileNaming` and `DownloadQueue`. The rest differs:

| Mac | Windows |
|---|---|
| AVFoundation decode and passthrough export | `MediaFoundation.cs`, plus `Mp4Tags.cs` for the iTunes tags |
| `SoundCloudDownloaderApp.swift`, `ContentView.swift` | `Program.cs`, `MainForm.cs`, `TrackListView.cs` (custom-painted rows: artwork, detail line, progress, buy-link and status glyphs from the Segoe MDL2 Assets font), `HintTextBox.cs` |
| `@AppStorage`, `UserDefaults` (client_id cache) | `Settings.cs`: `%LOCALAPPDATA%\SoundCloud Downloader\settings.json` and `client-id.txt` |
| `SoundCloudAccount.swift` (actor; `KeychainAccountStore`) | `Account.cs`: `SoundCloudAccount` (a class with locks and a `SemaphoreSlim`; `SoundCloudAccount.Shared`) and `AccountStore` (DPAPI file `account.dat`) |
| `SignInView.swift` (sheet) | `SignInForm.cs` (modal dialog) |
| `NSWorkspace` | `Shell.cs`: opens buy pages (`http`/`https` only), Show in Explorer via `SHOpenFolderAndSelectItems` |

**Two codebases now have to stay in sync**: a behaviour change in `Sources/` must be mirrored in `windows/`, and the
other way round.

## Media Foundation

- `MediaFoundation.cs` calls `IMFSourceReader`, `IMFSinkWriter`, `IMFSample` and `IMFMediaBuffer` through
  `delegate* unmanaged[Stdcall]` pointers at fixed vtable slots (IUnknown's 3 methods count first; see
  `mfobjects.h` and `mfreadwrite.h`). `[ComImport]` interfaces would mean redeclaring all 30 `IMFAttributes`
  methods in every derived interface. A wrong slot number isn't caught by the compiler: it calls another method.
- `MediaFoundation.RunAsync` runs the work on its own long-running thread with COM initialized as MTA, and starts
  Media Foundation once (`MFStartup`).
- **Decode** (AIFF): source reader on the first audio stream, output type set to float PCM. A mid-stream format
  change is an error. Windows' AAC and MP3 decoders clamp at ±1.0, so the Mac's limiting can't be reproduced:
  [Windows decoders clamp at full scale](windows-decoders-clamp-at-full-scale.md).
- **Remux** (as streamed, AAC): the native AAC type goes into a sink writer with `MF_TRANSCODE_CONTAINERTYPE` = MPEG4
  and converters disabled, so it fails rather than re-encodes. Then `Mp4Tags.WithTags` writes `moov/udta/meta/ilst`
  (title, artist, album, cover) itself, because Media Foundation has no API for these tags. It replaces any `udta`.
  When `moov` precedes `mdat`, it shifts the `stco`/`co64` chunk offsets by the size change.
- Media Foundation picks the reader and the container by file extension, so raw and remuxed files need the right
  one (`TrackDownloader.RawExtension`, `remux-<guid>.m4a`).
- Windows N editions lack Media Foundation. The error message says to install the Media Feature Pack.

## Other Windows specifics

- File names and the work folder follow Windows rules: [Download pipeline](download-pipeline.md#windows-app).
- `Net.cs`: `HttpClient.Timeout` is infinite, because it would cap whole downloads. Instead a 30 s idle timeout
  applies to the response headers and to each body read, as `URLSession` does on the Mac.
- `DownloadQueue` is used from the UI thread only. Its awaits resume on the WinForms synchronization context, and
  downloads run on the thread pool and report through `Progress<T>`. This is the counterpart of the Mac's main-thread
  rule ([Download queue and UI](download-queue-and-ui.md)). Download is Ctrl+Enter.
- Sign-in ([Optional SoundCloud sign-in](optional-soundcloud-sign-in.md)): `MainForm` passes
  `SoundCloudAccount.Shared` to `new DownloadQueue(SoundCloudAccount?)`. Its Account row shows `MainForm.AccountText`,
  the counterpart of `AccountStatus.summary`, and Sign Out asks for confirmation in a `MessageBox`.
  `SoundCloudAccount.Changed` fires on the thread pool during renewals, so `MainForm` marshals it with `BeginInvoke`.

## App icon

- Same design as the Mac icon (`Scripts/make-icon.swift`): orange gradient tile, white download arrow over a tray.
  `windows/make-icon.ps1` draws it with System.Drawing into `windows/SoundCloudDownloader/AppIcon.ico`, 16–256 px.
  Up to 48 px the shapes snap to whole pixels so they stay sharp; from 64 px the images are PNG-compressed.
- Unlike the Mac, which draws the icon on every build, the `.ico` is checked in, so `dotnet build`, the tests, CI and
  Visual Studio need no extra step. Rerun the script only after changing the drawing.
- The `.csproj` uses it twice: as `ApplicationIcon` (the `.exe`'s icon in Explorer, shortcuts and taskbar pins) and as
  an embedded resource that `AppIcon.Load` sets as `MainForm.Icon`. A WinForms window shows the default icon
  otherwise. `AppIconTests` check the sizes and the drawing.
- Windows PowerShell's .NET Framework `System.Drawing.Icon` can't read the PNG-compressed frames (`ToBitmap` throws).
  Windows itself and .NET 8 can.
