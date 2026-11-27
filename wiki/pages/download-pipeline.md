---
title: Download pipeline
type: component
summary: How TrackDownloader turns one track into a tagged file. It skips existing files, falls back to the next stream, downloads HLS or a single file, remuxes or tags, and moves the file into place atomically.
tags: [download, hls, tagging, avfoundation, files]
sources: []
updated: 2026-11-27
---

# Download pipeline

`TrackDownloader.download(track:into:album:progress:)` in `Sources/SoundCloudDownloader/TrackDownloader.swift`. It
uses `HLS.swift`, `Net.swift`, `Tagging.swift` and `FileNaming.swift`.

## Steps

1. **Skip check.** `FileNaming.baseName` builds `Artist - Title`. If the title already contains ` - ` or starts
   with the artist name, it uses the title alone. The name is sanitized: `/` and `:` are removed, no leading dot,
   at most 200 UTF-8 bytes. If `<baseName>.{m4a,mp3,opus,aac,ts}` already exists, the result is `.alreadyInFolder`.
   This is why pasting a playlist again fetches only its new tracks.
2. **Stream choice.** `StreamSelector.candidates` returns the streams best first
   ([Stream quality ranking](stream-quality-ranking.md)). If a candidate fails, the next one is tried. Cancellation
   is the exception: it is rethrown immediately.
3. **Work folder.** `FileManager.url(for: .itemReplacementDirectory, …, appropriateFor: directory)` creates a temp
   folder on the destination volume. The final move is therefore atomic, and partial files never show up in the
   user's folder. The folder is removed in a `defer`. If it can't be created, the system temp folder is used.
4. **Download.** `client.streamURL(for:)` returns the media URL, then:
   - HLS: `HLSDownloader` reads the playlist. For a master playlist it takes the variant with the highest
     `BANDWIDTH`. It refuses any `EXT-X-KEY` whose method is not `NONE`. It writes the `EXT-X-MAP` init segment,
     then every segment in order, into one file. Plain concatenation is enough: MP3 segments are raw frames, and
     init plus fMP4 fragments make a valid fragmented MP4. The raw file is named `.mp4` when there is an init
     segment; otherwise it keeps the segments' own extension, which AVFoundation uses to identify the format.
     Segments are fetched with `Net.dataWithRetry`: 3 attempts, retrying URL errors and HTTP 5xx.
   - Progressive: `Net.download`, a cancellable download task that reports progress through KVO.
5. **Tagging.** Tags are title, artist, album (the playlist title) and cover art (`t500x500` artwork, or the
   uploader's avatar).
   - MP3: `ID3Writer` writes a hand-built ID3v2.3 tag (UTF-16 text frames, `APIC` front cover) in front of the
     audio and drops any existing ID3v2 tag. It uses v2.3 because Finder and Music read that version most reliably.
   - AAC: `M4AWriter` runs an `AVAssetExportSession` with `AVAssetExportPresetPassthrough` to `.m4a` with iTunes
     metadata. This remuxes the audio without re-encoding it. If the export fails, the raw file is kept untagged
     and the format label gets ` (untagged)`.
   - Opus: the file is moved as is, untagged.
6. **Move.** The file goes into the folder through `FileNaming.availableURL`, which picks `Name (2).ext` if the
   name is taken.

Progress arrives as `DownloadProgress` callbacks (`preparing`, `downloading(fraction:format:)`, `finishing`) on
background threads. How the queue handles them: [Download queue and UI](download-queue-and-ui.md).

Related: [SoundCloud client](soundcloud-client.md), [SoundCloud API quirks](soundcloud-api-quirks.md).
