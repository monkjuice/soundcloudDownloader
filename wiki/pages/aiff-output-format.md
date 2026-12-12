---
title: AIFF output format
type: decision
summary: Tracks are saved as 16-bit AIFF with an ID3 chunk by default, because the user DJs with rekordbox and CDJs and reported .m4a not working there; AIFF plays on every CDJ generation. Decoded peaks above full scale go through a look-ahead limiter rather than being clipped or the whole track turned down (on Windows the OS decoders clip them first). "As streamed" keeps the old .m4a/.mp3 output. WAV, ALAC and MP3 320 were rejected.
tags: [audio, aiff, output, rekordbox, clipping, limiter, decision, windows]
sources: []
updated: 2026-12-12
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

## Overshooting peaks are limited

Found 2026-11-27, when the user said the track sounds good when streamed on soundcloud.com:

- The web player plays the same audio. Its `getUrl` (player bundle) filters transcodings by allowed quality (`SQ`
  by default, `HQ` only for Go+) and plays the first match, so free listeners hear `aac_160k`, the stream the app
  saves.
- But loud masters decode to peaks above 0 dBFS: the user's track peaked at +2.26 dBFS (13,706 of 18.6 M samples
  over full scale). The browser keeps them in float; the first AIFF version decoded straight to 16-bit integers
  and clipped every one of them. That was a real quality loss.

History of the fix:

- **1.1 (replaced)**: decode to float twice and scale the whole track by `0.999 / peak`. Clipping was gone, but
  the user reported "improved a lot, but the volume is a little bit lower": their track lost 2.3 dB. The CI live
  test showed that Flickermood needed it too (-1.4 dB).
- **1.2 (current)**: a single float decode, run through [`PeakLimiter`](peak-limiter.md), then `pcm16`. The
  algorithm was prototyped in Node on the user's decoded track first. RMS was -9.66 dBFS for the stream, -11.93
  after the 1.1 turn-down and -9.82 with the limiter. The peak stayed at -0.01 dBFS, with 0 samples over full
  scale and no alignment lag.

`convert` returns the deepest reduction in dB. Below -0.05 dB the row's format label reads
`→ AIFF, peaks limited by 2.3 dB`, and the README explains it.

Trade-off: a limiter does change the waveform for a few milliseconds around each peak, as mastering limiters do.
At reductions of a few dB this is far less audible than clipping, and it keeps the loudness. A whole-track
turn-down is cleaner but quieter, and the user noticed. Don't go back to a 16-bit `AVAssetReader` decode: it clips
the overshoot before the app sees it. The as-streamed `.m4a` is a passthrough and needs no fix.

**Windows** (since 2026-12-12): the [Windows app](windows-app.md) writes the same AIFF, but Windows' AAC and MP3
decoders clamp at ±1.0 even in float, so the overshoot is clipped before the limiter runs. Its rows say
`→ AIFF, N samples clipped by Windows' decoder` instead
([Windows decoders clamp at full scale](windows-decoders-clamp-at-full-scale.md)).

Still open: if the user has Go+ (or a DJ plan), their player streams HQ AAC 256k, which would explain "sounds better
on SoundCloud"; not confirmed with the user ([Stream quality ranking](stream-quality-ranking.md)).

## Rejected

- **WAV**: rekordbox supports tags in WAV poorly.
- **ALAC in `.m4a`**: it is the extension the user complained about, and older CDJs can't play it.
- **MP3 320**: macOS has no MP3 encoder (it would need a dependency), and it adds another lossy generation on top
  of the AAC stream.
- **Whole-track turn-down for overshoots** (1.1): it costs the full overshoot in loudness (see above).

## Consequences

- A limited AIFF stays close to the loudness of the stream (within 0.2 dB on the user's track). Its peaks
  differ slightly from the float decode.
- Files take about 10 MB per minute. An AIFF can't exceed 4 GB (32-bit chunk sizes); `TaggingError.tooLong` is
  thrown beyond that.
- If conversion fails, the track is saved as streamed and the row's format label reads `(AIFF failed: …)`. This
  always happens for Opus, which AVFoundation can't decode.
- "Already downloaded" depends on the format: `OutputFormat.existingFileExtensions` is `aiff`/`aif`/`opus` for
  AIFF and `m4a`/`mp3`/`opus`/`aac`/`ts` for as-streamed. Switching to AIFF therefore downloads again the tracks
  that exist only as `.m4a`/`.mp3`, and the other way round. `.opus` counts in both because Opus can never become
  AIFF. Remaining pitfall: a track whose AIFF conversion unexpectedly fell back to `.m4a`/`.mp3` is not found in
  AIFF mode, so pasting the playlist again downloads it again as `Name (2).ext`.
- AIFF shipped in version 1.1 (build 2) and the limiter in 1.2 (build 3), per `Resources/Info.plist`.

Related: [Download queue and UI](download-queue-and-ui.md) (the Save as picker).
