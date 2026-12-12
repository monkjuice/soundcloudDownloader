namespace SoundCloudDownloader;

/// <summary>
/// A look-ahead peak limiter for interleaved float audio, used before writing 16-bit AIFF. A port
/// of the Mac app's PeakLimiter; keep the two in step.
/// </summary>
/// <remarks>
/// Loud masters decode to peaks above full scale (lossy coding overshoots). Turning the whole
/// track down to fit them costs the full overshoot in loudness (2.3 dB on a track measured on
/// 2026-11-27); this limiter only lowers the gain for the few milliseconds around each peak, which
/// kept that track within 0.2 dB of its streamed level.
///
/// How it works, per frame (all channels share one gain, so the stereo image doesn't move):
/// the gain each frame needs is <c>ceiling / peak</c>; the minimum over the next <c>lookahead</c> frames is
/// taken, so the gain is already down when a peak arrives; it recovers with an exponential
/// release; and a moving average over <c>lookahead</c> frames smooths the attack. Every gain inside
/// that average is at most the one a peak needs, so no output sample exceeds <c>ceiling</c>. The
/// audio is delayed by the look-ahead internally; <see cref="Process"/> + <see cref="Finish"/> return every frame,
/// in place.
///
/// That guarantee only holds if the gains averaged for a frame were all computed with that frame
/// in view, which is not true at the very start of the audio. So the limiter is primed with
/// <c>lookahead - 1</c> frames of silence that are never output.
/// </remarks>
sealed class PeakLimiter
{
    readonly int lookahead;
    readonly float releaseCoefficient;
    readonly float[] delay;
    readonly float[] ratios;
    readonly double[] envelope;
    readonly float[] silence;
    int ratiosBelowOne;
    double envelopeSum;
    float previousGain = 1;
    long framesIn;
    long realFrames;

    public PeakLimiter(int channels, double sampleRate, float ceiling = 0.999f, double lookaheadSeconds = 0.0015, double releaseSeconds = 0.05)
    {
        if (channels <= 0 || sampleRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(channels), "The audio needs at least one channel and a sample rate.");
        }
        Channels = channels;
        Ceiling = ceiling;
        lookahead = Math.Max(1, (int)Math.Round(lookaheadSeconds * sampleRate, MidpointRounding.AwayFromZero));
        releaseCoefficient = (float)(1 - Math.Exp(-1 / (releaseSeconds * sampleRate)));
        delay = new float[lookahead * channels];
        ratios = Enumerable.Repeat(1f, lookahead).ToArray();
        envelope = Enumerable.Repeat(1.0, lookahead).ToArray();
        envelopeSum = lookahead;
        silence = new float[channels];
        PushSilence(LeadingFrames, null);
    }

    public int Channels { get; }
    public float Ceiling { get; }
    public float SmallestGain { get; private set; } = 1;

    /// <summary>Silent frames fed before the audio (see the remarks); never output.</summary>
    int LeadingFrames => lookahead - 1;

    /// <summary>The deepest gain reduction applied so far, in dB (0 when nothing needed limiting).</summary>
    public double GainReductionDecibels => 20 * Math.Log10(SmallestGain);

    /// <summary>Feeds interleaved samples; appends the frames that have left the look-ahead to <paramref name="output"/>.</summary>
    public void Process(ReadOnlySpan<float> samples, List<float> output)
    {
        for (var offset = 0; offset + Channels <= samples.Length; offset += Channels)
        {
            Step(samples.Slice(offset, Channels), isReal: true, output);
        }
    }

    /// <summary>Appends the frames still held in the look-ahead. Call once, after the last <see cref="Process"/>.</summary>
    public void Finish(List<float> output) => PushSilence(lookahead - 1, output);

    void PushSilence(int frames, List<float>? output)
    {
        for (var i = 0; i < frames; i++)
        {
            Step(silence, isReal: false, output);
        }
    }

    void Step(ReadOnlySpan<float> frameSamples, bool isReal, List<float>? output)
    {
        var slot = (int)(framesIn % lookahead);
        var peak = 0f;
        for (var channel = 0; channel < Channels; channel++)
        {
            var sample = frameSamples[channel];
            delay[slot * Channels + channel] = sample;
            var magnitude = Math.Abs(sample);
            if (magnitude > peak)
            {
                peak = magnitude;
            }
        }
        var ratio = peak > Ceiling ? Ceiling / peak : 1f;
        if (ratios[slot] < 1)
        {
            ratiosBelowOne -= 1;
        }
        ratios[slot] = ratio;
        if (ratio < 1)
        {
            ratiosBelowOne += 1;
        }
        framesIn += 1;
        if (isReal)
        {
            realFrames += 1;
        }

        // The frame whose whole look-ahead window is now known.
        var frame = framesIn - lookahead;
        if (frame < 0)
        {
            return;
        }
        var held = ratiosBelowOne == 0 ? 1f : ratios.Min();
        var smoothed = held < previousGain ? held : previousGain + (held - previousGain) * releaseCoefficient;
        // Float steps get too small to finish the release exactly; snap back to unity gain.
        if (held == 1 && 1 - smoothed < 1e-6f)
        {
            smoothed = 1;
        }
        previousGain = smoothed;
        var envelopeSlot = (int)(frame % lookahead);
        envelopeSum += smoothed - envelope[envelopeSlot];
        envelope[envelopeSlot] = smoothed;
        var gain = (float)(envelopeSum / lookahead);

        // Only frames of real audio are output: not the leading or trailing silence.
        if (output == null || frame < LeadingFrames || frame >= LeadingFrames + realFrames)
        {
            return;
        }
        SmallestGain = Math.Min(SmallestGain, gain);
        var start = envelopeSlot * Channels;
        for (var channel = 0; channel < Channels; channel++)
        {
            output.Add(delay[start + channel] * gain);
        }
    }
}
