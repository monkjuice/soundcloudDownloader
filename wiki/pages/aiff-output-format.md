---
title: AIFF output format
type: decision
summary: Tracks are saved as 16-bit AIFF with an ID3 chunk by default, because the user DJs with rekordbox and CDJs, which don't take .m4a. "As streamed" keeps the old .m4a/.mp3 output. WAV, ALAC and MP3 320 were rejected.
tags: [audio, aiff, output, rekordbox, decision]
sources: []
updated: 2026-11-27
---

# AIFF output format

## Context

User feedback on the first version (2026-11-27): "download quality is bad" and ".m4a is not supported by
rekordbox/CDJs". The user DJs. The quality complaint can't be fixed without a login: the free stream is the ceiling
([Stream quality ranking](stream-quality-ranking.md)). The file format complaint can be fixed.

## Decision

- `OutputFormat` (`TrackDownloader.swift`) has two cases. `.aiff`, labelled "AIFF (rekordbox, CDJs)", is the
  default. `.original`, labelled "As streamed (.m4a / .mp3)", keeps the 1.0 behaviour.
- `AIFFWriter` (`AIFFWriter.swift`) decodes the downloaded stream with AVFoundation to 16-bit PCM and writes the
  AIFF by hand. Tags go into an `ID3 ` chunk holding the same ID3v2.3 tag that `ID3Writer` builds for MP3. File
  format details: [Download pipeline](download-pipeline.md).
- Decoding to PCM loses nothing more than the stream already lost. It can't add quality back either; the UI says so
  (the help text on the picker and the footer).

## Rejected

- **WAV**: rekordbox supports tags in WAV poorly.
- **ALAC in `.m4a`**: it is the extension the user complained about, and older CDJs can't play it.
- **MP3 320**: macOS has no MP3 encoder (it would need a dependency), and it adds another lossy generation on top
  of the AAC stream.

## Consequences

- Files take about 10 MB per minute. An AIFF can't exceed 4 GB (32-bit chunk sizes); `TaggingError.tooLong` is
  thrown beyond that.
- If conversion fails, the track is saved as streamed and the row's format label reads `(AIFF failed: …)`. This
  always happens for Opus, which AVFoundation can't decode.
- "Already downloaded" depends on the format: `OutputFormat.existingFileExtensions` is `aiff`/`aif`/`opus` for
  AIFF and `m4a`/`mp3`/`opus`/`aac`/`ts` for as-streamed. Switching to AIFF therefore downloads again the tracks
  that exist only as `.m4a`/`.mp3`, and the other way round. `.opus` counts in both because Opus can never become
  AIFF. Remaining pitfall: a track whose AIFF conversion unexpectedly fell back to `.m4a`/`.mp3` is not found in
  AIFF mode, so pasting the playlist again downloads it again as `Name (2).ext`.
- Shipped in version 1.1 (build 2, `Resources/Info.plist`).

Related: [Download queue and UI](download-queue-and-ui.md) (the Save as picker).
