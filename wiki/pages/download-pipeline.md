---
title: Download pipeline
type: component
summary: How TrackDownloader turns one track into a tagged file. It skips files already saved in the chosen format, falls back to the next stream, downloads HLS or a single file, converts to AIFF or remuxes/tags as streamed, and moves the file into place atomically.
tags: [download, hls, tagging, avfoundation, aiff, clipping, limiter, files, windows]
sources: []
updated: 2026-12-12
---

# Download pipeline

`TrackDownloader.download(track:into:album:format:progress:)` in `Sources/SoundCloudDownloader/TrackDownloader.swift`.
It uses `HLS.swift`, `Net.swift`, `AIFFWriter.swift`, `PeakLimiter.swift`, `Tagging.swift` and `FileNaming.swift`. `format` is an
`OutputFormat` ([AIFF output format](aiff-output-format.md)).

## Steps

1. **Skip check.** `FileNaming.baseName` builds `Artist - Title`. If the title already contains ` - ` or starts
   with the artist name, it uses the title alone. The name is sanitized: `/` and `:` are removed, no leading dot,
   at most 200 UTF-8 bytes. If `<baseName>.<ext>` exists for one of `format.existingFileExtensions` (`aiff`/`aif`/`opus`
   for AIFF, `m4a`/`mp3`/`opus`/`aac`/`ts` as streamed), the result is `.alreadyInFolder`. This is why pasting a
   playlist again fetches only its new tracks, and why switching format downloads again every track not saved as
   `.opus` (Opus-only tracks always end up as `.opus`, so it counts in both formats).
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
5. **Conversion and tagging.** Tags are title, artist, album (the playlist title) and cover art (`t500x500`
   artwork, or the uploader's avatar).
   - AIFF (default): `AIFFWriter.convert` reads the file once with `AVAssetReader` as interleaved 32-bit float
     PCM (`decode(_:track:_:)`). Every buffer goes through a [`PeakLimiter`](peak-limiter.md), which is created from
     the first buffer's channel count and sample rate and flushed with `finish` at the end. Then big-endian 16-bit
     samples are written through `pcm16` (round, clamp rather than wrap, NaN → 0). Float is required because lossy
     decoding overshoots full scale ([AIFF output format](aiff-output-format.md)). It
     reserves the 54-byte header (FORM + COMM + SSND header), streams the samples, appends an `ID3 ` chunk, then
     seeks back and writes the header, because the sizes are only known at the end. COMM stores the sample rate as
     an 80-bit IEEE extended float (`extended80`). Chunks must have an even length: the ID3 tag gets a pad byte
     that its chunk size doesn't count, though the FORM size does. Any error other than cancellation falls back to
     the as-streamed path below, with the label note `(AIFF failed: …)`. Success adds `→ AIFF` to the label, or
     `→ AIFF, peaks limited by 2.3 dB` when the returned deepest reduction is below -0.05 dB.
   - As streamed, MP3: `ID3Writer` writes a hand-built ID3v2.3 tag (UTF-16 text frames, `APIC` front cover) in
     front of the audio and drops any existing ID3v2 tag. It uses v2.3 because Finder and Music read that version
     most reliably.
   - As streamed, AAC: `M4AWriter` runs an `AVAssetExportSession` with `AVAssetExportPresetPassthrough` to `.m4a`
     with iTunes metadata. This remuxes the audio without re-encoding it. If the export fails, the raw file is kept
     untagged and the format label gets ` (untagged)`.
   - Opus: the file is moved as is, untagged. In AIFF mode this happens through the fallback, since AVFoundation
     can't decode Opus.
6. **Move.** The file goes into the folder through `FileNaming.availableURL`, which picks `Name (2).ext` if the
   name is taken.

Progress arrives as `DownloadProgress` callbacks (`preparing`, `downloading(fraction:format:)`, `finishing`) on
background threads. How the queue handles them: [Download queue and UI](download-queue-and-ui.md).

## Windows app

`windows/SoundCloudDownloader/TrackDownloader.cs` follows the same steps ([Windows app](windows-app.md)), with
Media Foundation in place of AVFoundation. Differences:

- **Names** (`FileNaming.Sanitize`): `/ \ : |` become `-`, `"` becomes `'`, and `? * < >` are dropped. Control and
  format characters are stripped, whitespace runs become one space, and dots and spaces are trimmed at both ends, because Windows drops trailing ones
  itself, which would break the skip check. Names are cut at 120 UTF-16 characters, without splitting a surrogate
  pair, to stay within 260-character paths. Reserved device names (`CON`, `NUL`, `COM1`…, also with an extension)
  get a `_` prefix. An empty name becomes `Untitled`. So a track can get a different file name than on the Mac.
- **Work folder**: `%TEMP%\SoundCloudDownloader-<guid>` when `%TEMP%` is on the destination's drive, otherwise a
  hidden `.SoundCloudDownloader-<guid>` folder inside the destination. Either way the final `File.Move` is a
  rename on the same drive.
- **AIFF**: the peaks are already clipped by the decoder
  ([Windows decoders clamp at full scale](windows-decoders-clamp-at-full-scale.md)).
- **As streamed, AAC**: a Media Foundation remux to `.m4a`, then `Mp4Tags` writes the tags.

Related: [SoundCloud client](soundcloud-client.md), [SoundCloud API quirks](soundcloud-api-quirks.md).
