---
title: Peak limiter
type: component
summary: PeakLimiter, the look-ahead brickwall limiter AIFFWriter runs on decoded float audio so overshooting peaks fit 16 bits. Ceiling 0.999, channels linked, 1.5 ms look-ahead, 50 ms release; output stays sample-aligned with the input and is bit-identical when nothing overshoots.
tags: [audio, aiff, limiter, clipping, avfoundation, windows]
sources: []
updated: 2026-12-12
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

That premise fails at the start of the audio, where the average still holds the initial placeholder gains of 1.0.
So `init` primes the limiter with `leadingFrames` (`lookahead - 1`) silent frames that are never output (shared
helper `pushSilence(frames:into:)`, also used by `finish`). Only frames in `[leadingFrames, leadingFrames +
realFrames)` are emitted. Without priming, a peak in the first ~66 frames escaped: in the prototype a frame-0
spike of 2.0 came out at 1.98, and at 0.999 with priming (fixed in commit 2f351f7).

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
- Prototype checks on ffmpeg-decoded audio can miss AVFoundation's decoder behaviour at the edges. The
  start-of-audio hole above only surfaced when CI failed `testLimitsOvershootingPeaksInsteadOfClipping` with a
  sample at 32768: AVFoundation's decode of `hot-aac.mp4` overshoots on sample 0, ffmpeg's (used by the Node
  prototype) doesn't. Test edge cases on what AVFoundation actually decodes.
- **Windows**: `windows/SoundCloudDownloader/PeakLimiter.cs` is an exact port and runs the same way, but Windows'
  decoders clamp at ±1.0, so it never sees an overshoot there. It only lowers full-scale samples to the ceiling, and
  the row reports clipped samples instead of a reduction
  ([Windows decoders clamp at full scale](windows-decoders-clamp-at-full-scale.md)). Changes to the algorithm must
  be made in both files.

Tests: `PeakLimiterTests` on both platforms ([Build, run and test](build-run-test.md)).
