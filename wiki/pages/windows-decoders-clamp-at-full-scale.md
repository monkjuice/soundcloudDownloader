---
title: Windows decoders clamp at full scale
type: gotcha
summary: Windows' built-in AAC and MP3 decoders clamp their float output to ±1.0, so overshooting peaks are already clipped before the peak limiter sees them. The Windows app can't reproduce the Mac's "peaks limited by N dB"; it counts the samples at full scale and says "N samples clipped by Windows' decoder" instead.
tags: [windows, media-foundation, audio, aiff, clipping, limiter]
sources: []
updated: 2026-12-12
---

# Windows decoders clamp at full scale

## What happens

On the Mac, AVFoundation decodes loud masters to float samples above 1.0, and the [Peak limiter](peak-limiter.md)
brings them under the ceiling ([AIFF output format](aiff-output-format.md)). Windows' Media Foundation decoders
clamp their float output to ±1.0, so the overshoot is already clipped when the [Windows app](windows-app.md) gets the
samples. Asking the source reader for float, as `MediaFoundation.Decode` does, doesn't prevent it.

Measured on Windows 11 23H2, 2026-12-12:

- The source reader adds no converter: the chain is only the decoder.
- Driving the AAC decoder MFT directly still peaks at exactly 1.0.
- An MP3 square wave decodes with 38,948 samples at exactly 1.0.

## What the app does

- `AiffWriter` counts decoded samples with `|x| >= 1.0` (`AiffConversion.ClippedSamples`). A sample that is
  legitimately at exactly full scale counts too; the two can't be told apart.
- `TrackDownloader.AiffLabel` gives the count priority over the limiter's reduction, for example
  `AAC 160 kbps → AIFF, 12,971 samples clipped by Windows' decoder` (Forss – Flickermood). The Mac label
  `→ AIFF, peaks limited by N dB` only appears on Windows when nothing was clipped.
- The limiter still runs. It lowers the 1.0 samples to the 0.999 ceiling, so nothing sits on the 16-bit rails, and it
  would matter if a future decoder delivered overshoots.
- `AiffWriterTests.LimitsOrReportsOvershootingPeaks` accepts either outcome for `hot-aac.mp4`: limited (Mac
  behaviour) or reported as clipped. Either way the label must not be a plain `→ AIFF`.

## Consequence

On Windows, AIFFs of loud masters have the clipping the Mac app was changed to avoid. The as-streamed `.m4a`/`.mp3`
is a remux or passthrough without decoding, so it is unaffected.

## Possible fixes (not done)

- An own AAC-LC decoder in C#: large, because it needs the ISO Huffman tables.
- For MP3 only, lower the `global_gain` of the frames before decoding: a lossless pre-attenuation.
