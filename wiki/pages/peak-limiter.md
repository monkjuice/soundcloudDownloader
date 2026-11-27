---
title: Peak limiter
type: component
summary: PeakLimiter, the look-ahead brickwall limiter AIFFWriter runs on decoded float audio so overshooting peaks fit 16 bits. Ceiling 0.999, channels linked, 1.5 ms look-ahead, 50 ms release; output stays sample-aligned with the input and is bit-identical when nothing overshoots.
tags: [audio, aiff, limiter, clipping]
sources: []
updated: 2026-11-27
---

# Peak limiter

`PeakLimiter` (`Sources/SoundCloudDownloader/PeakLimiter.swift`, since 1.2) is used only by `AIFFWriter.convert`,
between the float decode and `pcm16` ([Download pipeline](download-pipeline.md)). Why a limiter rather than a
whole-track gain: [AIFF output format](aiff-output-format.md).

## Algorithm, per frame

1. **Required ratio**: `ceiling / peak`, with the ceiling at 0.999 and the peak taken across all channels. All
   channels share one gain, so the stereo image doesn't move.
2. **Hold**: the minimum ratio over the next `lookahead` frames (1.5 ms, 66 frames at 44.1 kHz). A count of the
   ratios below 1 in the window gives a fast path: the `min()` scan only runs near peaks.
3. **Release**: the gain drops at once and recovers exponentially (50 ms).
4. **Smoothing**: a moving average of that gain over `lookahead` frames, which softens the attack.

No output sample can exceed the ceiling. Every gain inside a peak's moving average was computed while that peak
was inside the hold window, so each one is at most the ratio the peak needs, and so is their average.

## Interface

- The audio is delayed by the look-ahead internally. `process(_:into:)` appends the frames that have left the
  look-ahead. `finish(into:)` feeds `lookahead - 1` silent frames and appends the rest. Together they return every
  input frame at its original position, so the output has no latency shift. Splitting the input into different
  whole-frame chunks gives identical output.
- `gainReductionDecibels` is the deepest reduction applied (0 when nothing overshot). `convert` returns it for the
  row label.

## Gotchas

- When the release gets within 1e-6 of unity, it snaps to exactly 1. Otherwise Float steps become too small to
  finish the exponential, so the gain would stay just below 1 after the first peak and later audio would never
  pass through unchanged.
- Audio that fits passes through bit-identical (tested), so quiet tracks are untouched and never boosted.
- Release tuning (Node prototype on the user's track, 2026-11-27): 50 ms kept RMS at -9.82 dBFS and 200 ms gave
  -9.97, against -9.66 for the stream. A longer release costs loudness.

Tests: `PeakLimiterTests` ([Build, run and test](build-run-test.md)).
