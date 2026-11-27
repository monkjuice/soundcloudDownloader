# SoundCloud Downloader

A small native macOS app (SwiftUI, macOS 12 Monterey or later) for saving SoundCloud tracks and
playlists to a folder in the best quality SoundCloud streams them. No Python, no Homebrew, no
third-party packages, and no SoundCloud account.

Paste a playlist link or a list of track links, pick a folder, and click **Download**.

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

## Quality

The app downloads exactly what SoundCloud streams, without re-encoding, and picks the best
stream each track offers:

| SoundCloud offers | You get |
|---|---|
| AAC 160 kbps (most tracks today) | `.m4a` |
| MP3 128 kbps (older uploads) | `.mp3` |
| AAC 96 kbps only | `.m4a` |
| Opus 64 kbps only (rare) | `.opus` (not playable in Apple Music) |

Converting to another format can't add quality back, so the app doesn't. SoundCloud's higher
"Go+" quality and artists' original uploads require a signed-in account and aren't used.

Tracks that can't be saved are marked with the reason: Go+ tracks that only offer a 30-second
preview to non-subscribers, DRM-protected tracks, and tracks blocked in your country.

## How it works

The app talks to SoundCloud the same way soundcloud.com's own web player does: it reads the
public web client id from the site's JavaScript, resolves links with `api-v2.soundcloud.com`,
asks for the stream address, downloads the HLS segments (or single file) and joins them. AAC is
remuxed into a regular `.m4a` with AVFoundation; MP3 gets an ID3 tag. Everything is assembled in
a temporary folder, so half-finished files never appear in your download folder.

Code: `Sources/SoundCloudDownloader/` — `SoundCloudClient.swift` (API), `StreamSelector.swift`
(choosing the stream), `HLS.swift`, `Tagging.swift`, `TrackDownloader.swift` (one track),
`DownloadQueue.swift` (the list and the parallel downloads), `ContentView.swift` (the window).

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

Only download what you have the right to download.
