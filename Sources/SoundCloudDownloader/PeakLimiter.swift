import Foundation

/// A look-ahead peak limiter for interleaved float audio, used before writing 16-bit AIFF.
///
/// Loud masters decode to peaks above full scale (lossy coding overshoots). Turning the whole
/// track down to fit them costs the full overshoot in loudness (2.3 dB on a track measured on
/// 2026-11-27); this limiter only lowers the gain for the few milliseconds around each peak, which
/// kept that track within 0.2 dB of its streamed level.
///
/// How it works, per frame (all channels share one gain, so the stereo image doesn't move):
/// the gain each frame needs is `ceiling / peak`; the minimum over the next `lookahead` frames is
/// taken, so the gain is already down when a peak arrives; it recovers with an exponential
/// release; and a moving average over `lookahead` frames smooths the attack. Every gain inside
/// that average is at most the one a peak needs, so no output sample exceeds `ceiling`. The
/// audio is delayed by the look-ahead internally; `process` + `finish` return every frame,
/// in place.
///
/// That guarantee only holds if the gains averaged for a frame were all computed with that frame
/// in view, which is not true at the very start of the audio. So the limiter is primed with
/// `lookahead - 1` frames of silence that are never output. Without them, a peak in the first
/// 1.5 ms passed almost unlimited (AVFoundation's decode of a test file overshoots on sample 0).
struct PeakLimiter {
    let channels: Int
    let ceiling: Float
    private let lookahead: Int
    private let releaseCoefficient: Float

    private var delay: [Float]
    private var ratios: [Float]
    private var ratiosBelowOne = 0
    private var envelope: [Double]
    private var envelopeSum: Double
    private var previousGain: Float = 1
    private var framesIn = 0
    private var realFrames = 0
    private(set) var smallestGain: Float = 1

    init(channels: Int, sampleRate: Double, ceiling: Float = 0.999, lookaheadSeconds: Double = 0.0015, releaseSeconds: Double = 0.05) {
        precondition(channels > 0 && sampleRate > 0)
        self.channels = channels
        self.ceiling = ceiling
        lookahead = Swift.max(1, Int((lookaheadSeconds * sampleRate).rounded()))
        releaseCoefficient = Float(1 - exp(-1 / (releaseSeconds * sampleRate)))
        delay = [Float](repeating: 0, count: lookahead * channels)
        ratios = [Float](repeating: 1, count: lookahead)
        envelope = [Double](repeating: 1, count: lookahead)
        envelopeSum = Double(lookahead)
        var discarded: [Float] = []
        pushSilence(frames: leadingFrames, into: &discarded)
    }

    /// Silent frames fed before the audio (see the type's documentation); never output.
    private var leadingFrames: Int {
        lookahead - 1
    }

    /// The deepest gain reduction applied so far, in dB (0 when nothing needed limiting).
    var gainReductionDecibels: Double {
        20 * log10(Double(smallestGain))
    }

    /// Feeds interleaved samples; appends the frames that have left the look-ahead to `output`.
    mutating func process(_ samples: UnsafeBufferPointer<Float>, into output: inout [Float]) {
        var offset = 0
        while offset + channels <= samples.count {
            step(samples, offset: offset, isReal: true, into: &output)
            offset += channels
        }
    }

    /// Appends the frames still held in the look-ahead. Call once, after the last `process`.
    mutating func finish(into output: inout [Float]) {
        pushSilence(frames: lookahead - 1, into: &output)
    }

    private mutating func pushSilence(frames: Int, into output: inout [Float]) {
        let silence = [Float](repeating: 0, count: channels)
        silence.withUnsafeBufferPointer { (buffer: UnsafeBufferPointer<Float>) -> Void in
            for _ in 0..<frames {
                step(buffer, offset: 0, isReal: false, into: &output)
            }
        }
    }

    private mutating func step(_ source: UnsafeBufferPointer<Float>, offset: Int, isReal: Bool, into output: inout [Float]) {
        let slot = framesIn % lookahead
        var peak: Float = 0
        for channel in 0..<channels {
            let sample = source[offset + channel]
            delay[slot * channels + channel] = sample
            let magnitude = abs(sample)
            if magnitude > peak {
                peak = magnitude
            }
        }
        let ratio: Float = peak > ceiling ? ceiling / peak : 1
        if ratios[slot] < 1 {
            ratiosBelowOne -= 1
        }
        ratios[slot] = ratio
        if ratio < 1 {
            ratiosBelowOne += 1
        }
        framesIn += 1
        if isReal {
            realFrames += 1
        }

        // The frame whose whole look-ahead window is now known.
        let frame = framesIn - lookahead
        guard frame >= 0 else { return }
        let held: Float = ratiosBelowOne == 0 ? 1 : (ratios.min() ?? 1)
        var smoothed: Float = held < previousGain ? held : previousGain + (held - previousGain) * releaseCoefficient
        // Float steps get too small to finish the release exactly; snap back to unity gain.
        if held == 1 && 1 - smoothed < 1e-6 {
            smoothed = 1
        }
        previousGain = smoothed
        let envelopeSlot = frame % lookahead
        envelopeSum += Double(smoothed) - envelope[envelopeSlot]
        envelope[envelopeSlot] = Double(smoothed)
        let gain = Float(envelopeSum / Double(lookahead))

        // Only frames of real audio are output: not the leading or trailing silence.
        guard frame >= leadingFrames && frame < leadingFrames + realFrames else { return }
        smallestGain = Swift.min(smallestGain, gain)
        let start = (frame % lookahead) * channels
        for channel in 0..<channels {
            output.append(delay[start + channel] * gain)
        }
    }
}
