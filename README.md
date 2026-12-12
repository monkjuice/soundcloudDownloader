# SoundCloud Downloader

A small native macOS app (SwiftUI, macOS 12 Monterey or later) for saving SoundCloud tracks and
playlists to a folder in the best quality SoundCloud streams them. No Python, no Homebrew, no
third-party packages, and no SoundCloud account.

Paste a playlist link or a list of track links, pick a folder, and click **Download**.

There is also a [Windows version](#windows-version) (Windows 10 and 11, 64-bit) that does the
same.

## Get the app

### Build it on your Mac (recommended)

1. Install Apple's command line tools once (skip this if you have Xcode). In Terminal:
   ```sh
   xcode-select --install
   ```
2. Download this repository (green **Code** button → **Download ZIP**, then unzip it), open
   Terminal in that folder and run:
   ```sh
   bash build.sh
   ```
3. `build/SoundCloud Downloader.app` is ready. Drag it to **Applications** and double-click it.

An app you build yourself opens without any security prompt.

### Or download a ready-made build

Every push builds the app on GitHub (works on both Apple Silicon and Intel Macs). Open the
repository's **Actions** tab, choose the latest successful run, and download
**SoundCloud-Downloader** from the bottom of the page. Unzip it. The app isn't notarized by Apple,
so the first time you open it, **right-click it → Open → Open**. After that a double-click is
enough.

## Windows version

The Windows app lives in `windows/` (C#, .NET 8, WinForms). It has the same window, options
and tags as the Mac app, and no third-party packages either. It's a single
`SoundCloud Downloader.exe` that runs without installing anything, .NET included.

- **Download a ready-made build**: open the repository's **Actions** tab, choose the latest
  successful run, and download **SoundCloud-Downloader-Windows**. Unzip it and double-click
  `SoundCloud Downloader.exe`. The exe isn't signed, so the first time Windows may show
  "Windows protected your PC": click **More info → Run anyway**.
- **Or build it yourself**: install the [.NET 8 SDK](https://dotnet.microsoft.com/download), then
  run this in PowerShell in the repository folder:
  ```powershell
  powershell -ExecutionPolicy Bypass -File windows\build.ps1
  ```
  The app is `build\windows\SoundCloud Downloader.exe`.

Differences from the Mac app:

- **AIFF and loud masters**: Windows' built-in AAC and MP3 decoders already clip peaks above
  full scale while decoding, before the app sees them, so the peak limiter can't rescue them. The
  list says when this happened, e.g. "→ AIFF, 12,971 samples clipped by Windows' decoder". That
  is usually a tiny fraction of the track (12,971 of about 19 million samples there). If it
  matters for a track, the Mac app's AIFF of it limits those peaks instead of clipping them.
- Settings and the cached SoundCloud client id are in `%LOCALAPPDATA%\SoundCloud Downloader`.
  The default folder is `Music\SoundCloud`.
- Windows "N" editions need Microsoft's Media Feature Pack, which provides the AAC and MP3
  decoders.
- **Ctrl+Enter** starts the download.

## Using it

- **Links**: paste any mix of track links, playlist/album links (`/sets/...`), private links
  (with their `s-...` token) and `on.soundcloud.com` share links, one per line or mixed with other
  text. Tracking parameters like `?si=...` are fine.
- **Folder**: the default is `~/Music/SoundCloud`. With **Put each playlist in its own folder**
  on, a playlist goes into a subfolder named after it.
- Three tracks download at a time. Files are named `Artist - Title` and tagged with title,
  artist, album (the playlist name) and cover art.
- Tracks already in the folder are skipped, so you can paste the same playlist again later to
  fetch only new tracks.
- **Stop** halts everything; **Retry Failed** tries failed or stopped tracks again.
- **Save as**:
  - **AIFF (rekordbox, CDJs)**, the default: uncompressed 16-bit AIFF with tags and cover art.
    It plays in rekordbox and on every CDJ generation, and takes about 10 MB per minute. Loud
    masters often decode to peaks above full scale, which a 16-bit file can't hold. Instead of
    clipping them, a peak limiter lowers the level only for the few milliseconds around those
    peaks, so the track keeps its loudness (within about 0.2 dB on a +2.3 dB master). The list
    shows when this happened, e.g. "peaks limited by 2.3 dB".
  - **As streamed**: the stream untouched (`.m4a` or `.mp3`), only tagged.
- The 🔗 link icon next to a track opens the uploader's buy / free-download page (Bandcamp,
  Hypeddit, …) when they set one. That is where a better-quality file usually is.

## Quality

The app picks the best stream SoundCloud offers for each track and never re-encodes it lossily:

| SoundCloud offers | As streamed | AIFF |
|---|---|---|
| AAC 160 kbps (most tracks today) | `.m4a` | `.aiff` |
| MP3 128 kbps (older uploads) | `.mp3` | `.aiff` |
| AAC 96 kbps only | `.m4a` | `.aiff` |
| Opus 64 kbps only (rare) | `.opus` | `.opus` (AIFF not possible) |

**This is a ceiling set by SoundCloud, not by the app.** The free AAC 160 kbps stream is cut off
at about 16 kHz. Any free download site serves the same stream; a site offering "320 kbps MP3"
of a SoundCloud track is re-encoding this same audio into a bigger file. AIFF can't add back
what SoundCloud didn't send either; it only makes the file playable everywhere.
Better sources need something else: SoundCloud Go+ (AAC 256 kbps, needs a paid account), the
artist's own download (needs a signed-in account), or the buy / free-download link.

Tracks that can't be saved are marked with the reason: Go+ tracks that only offer a 30-second
preview to non-subscribers, DRM-protected tracks, and tracks blocked in your country.

## How it works

The app talks to SoundCloud the same way soundcloud.com's own web player does: it reads the
public web client id from the site's JavaScript, resolves links with `api-v2.soundcloud.com`,
asks for the stream address, downloads the HLS segments (or single file) and joins them. For
AIFF, AVFoundation decodes the audio to 16-bit PCM and the app writes the AIFF file with an ID3
chunk for the tags. As streamed, AAC is remuxed into a regular `.m4a` and MP3 gets an ID3 tag.
Everything is assembled in a temporary folder, so half-finished files never appear in your
download folder.

Code: `Sources/SoundCloudDownloader/` — `SoundCloudClient.swift` (API), `StreamSelector.swift`
(choosing the stream), `HLS.swift`, `AIFFWriter.swift` + `PeakLimiter.swift`, `Tagging.swift`, `TrackDownloader.swift` (one track),
`DownloadQueue.swift` (the list and the parallel downloads), `ContentView.swift` (the window).

The Windows app in `windows/SoundCloudDownloader/` mirrors these files one to one
(`SoundCloudClient.cs`, `StreamSelector.cs`, …, `MainForm.cs` for the window), with Media
Foundation (`MediaFoundation.cs`) in place of AVFoundation. A change to one app should be made to
the other too.

## Development

```sh
swift test                              # unit tests (needs Xcode, for XCTest)
SC_LIVE_TESTS=1 swift test --filter LiveSoundCloudTests   # end-to-end against soundcloud.com
./build.sh --universal                  # app for Apple Silicon and Intel
open Package.swift                      # work on it in Xcode
```

Keep the code compatible with Swift 5.5 / 5.6 (Xcode and command line tools 13.x, the newest that
run on macOS 12.1) and the macOS 12 SDK: no `if let x {` shorthand, no `Regex`, no type inference
from multi-statement closures, no APIs newer than macOS 12. CI builds with a newer Xcode against
a macOS 12 deployment target, which catches newer APIs but not newer Swift syntax.

Windows (needs the .NET 8 SDK; in PowerShell):

```powershell
dotnet test windows\SoundCloudDownloader.sln --filter "TestCategory!=Live"   # unit tests
$env:SC_LIVE_TESTS = '1'; dotnet test windows\SoundCloudDownloader.sln --filter "TestCategory=Live"
powershell -ExecutionPolicy Bypass -File windows\build.ps1                     # the .exe
powershell -ExecutionPolicy Bypass -File windows\make-icon.ps1                 # redraw AppIcon.ico
```

Open `windows\SoundCloudDownloader.sln` in Visual Studio to work on it there.

Only download what you have the right to download.
