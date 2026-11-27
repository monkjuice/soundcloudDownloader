---
title: AIFF output format
type: decision
summary: Tracks are saved as 16-bit AIFF with an ID3 chunk by default, because the user DJs with rekordbox and CDJs and reported .m4a not working there; AIFF plays on every CDJ generation. Loud tracks whose decoded peaks exceed full scale are turned down just enough not to clip. "As streamed" keeps the old .m4a/.mp3 output. WAV, ALAC and MP3 320 were rejected.
tags: [audio, aiff, output, rekordbox, clipping, decision]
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
- `AIFFWriter` (`AIFFWriter.swift`) decodes the downloaded stream with AVFoundation to float PCM, writes 16-bit
  samples and builds the AIFF by hand. Tags go into an `ID3 ` chunk holding the same ID3v2.3 tag that `ID3Writer`
  builds for MP3. File format details: [Download pipeline](download-pipeline.md).
- Decoding to PCM loses nothing more than the stream already lost, as long as overshooting peaks are not clipped
  (next section). It can't add quality back either; the UI says so (the help text on the picker and the footer).

## Loud tracks are turned down

Found 2026-11-27, when the user said the track sounds good when streamed on soundcloud.com:

- The web player plays the same audio. Its `getUrl` (player bundle) filters transcodings by allowed quality (`SQ`
  by default, `HQ` only for Go+) and plays the first match, so free listeners hear `aac_160k`, the stream the app
  saves.
- But loud masters decode to peaks above 0 dBFS: the user's track peaked at +2.26 dBFS (13,706 of 18.6 M samples
  over full scale). The browser keeps them in float; the first AIFF version decoded straight to 16-bit integers
  and clipped every one of them. That was a real quality loss.

Fix: `AIFFWriter.convert` decodes to 32-bit float twice. Pass 1 finds the peak; pass 2 writes with
`gain = peak > 0.999 ? 0.999 / peak : 1`. Quiet tracks are never boosted. `convert` returns the gain in dB, and
below -0.05 dB the row's format label reads `→ AIFF, -2.3 dB to avoid clipping` (README explains it too). Don't
go back to a 16-bit `AVAssetReader` decode: it clips the overshoot before the app sees it. The as-streamed `.m4a`
is a passthrough and needs no fix.

Still open: if the user has Go+ (or a DJ plan), their player streams HQ AAC 256k, which would explain "sounds better
on SoundCloud"; not confirmed with the user ([Stream quality ranking](stream-quality-ranking.md)).

## Rejected

- **WAV**: rekordbox supports tags in WAV poorly.
- **ALAC in `.m4a`**: it is the extension the user complained about, and older CDJs can't play it.
- **MP3 320**: macOS has no MP3 encoder (it would need a dependency), and it adds another lossy generation on top
  of the AAC stream.

## Consequences

- The stream is decoded twice, so conversion takes about twice the decode time. A turned-down AIFF is quieter
  than the as-streamed file of the same track.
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
