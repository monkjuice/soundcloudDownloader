namespace SoundCloudDownloader.Tests;

[TestClass]
public sealed class PeakLimiterTests
{
    const double SampleRate = 44100;

    /// <summary>Runs interleaved stereo samples through a limiter, <paramref name="chunk"/> samples at a time.</summary>
    static (List<float> Output, double ReductionDecibels) Limit(float[] input, int? chunk = null)
    {
        var limiter = new PeakLimiter(2, SampleRate);
        var output = new List<float>();
        var size = chunk ?? input.Length;
        for (var start = 0; start < input.Length; start += size)
        {
            limiter.Process(input.AsSpan(start, Math.Min(size, input.Length - start)), output);
        }
        limiter.Finish(output);
        return (output, limiter.GainReductionDecibels);
    }

    /// <summary>A steady tone at -6 dBFS: loud, but every sample fits.</summary>
    static float[] Tone(int frames)
    {
        var samples = new float[frames * 2];
        for (var frame = 0; frame < frames; frame++)
        {
            var value = (float)(0.5 * Math.Sin(2 * Math.PI * 100 * frame / SampleRate));
            samples[frame * 2] = value;
            samples[frame * 2 + 1] = value;
        }
        return samples;
    }

    static float Loudest(IEnumerable<float> samples) => samples.Max(Math.Abs);

    [TestMethod]
    public void PassesAudioThatFitsThroughUnchanged()
    {
        var input = Tone(5000);
        var result = Limit(input);
        CollectionAssert.AreEqual(input, result.Output);
        Assert.AreEqual(0, result.ReductionDecibels);
    }

    [TestMethod]
    public void KeepsEveryFrameInPlaceEvenForTinyInputs()
    {
        var input = new[] { 0.1f, -0.1f, 0.2f, -0.2f, 0.3f, -0.3f };
        CollectionAssert.AreEqual(input, Limit(input).Output);
    }

    [TestMethod]
    public void LimitsASpikeWhereItIsAndLeavesEarlierAudioAlone()
    {
        // Two seconds, so there is audio "a second later" to check the release against.
        var input = Tone((int)SampleRate * 2);
        const int spike = 10000;
        input[spike * 2] = 2.0f; // +6 dBFS, left channel only
        var result = Limit(input);

        Assert.AreEqual(input.Length, result.Output.Count);
        var loudest = Loudest(result.Output);
        Assert.IsTrue(loudest <= 0.999f + 1e-6f, $"loudest {loudest}");
        // The spike is still the loudest moment, at the same position: nothing was shifted.
        Assert.AreEqual(spike * 2, result.Output.IndexOf(loudest));
        // Both channels are turned down together, so the stereo image doesn't move.
        Assert.AreEqual(input[spike * 2 + 1] * (result.Output[spike * 2] / 2.0f), result.Output[spike * 2 + 1], 1e-4f);
        // Well before the spike's look-ahead window, the audio is untouched.
        CollectionAssert.AreEqual(input[..((spike - 200) * 2)], result.Output.GetRange(0, (spike - 200) * 2));
        // A second later the gain has recovered.
        var later = (spike + (int)SampleRate) * 2;
        Assert.AreEqual(input[later], result.Output[later], 1e-4f);
        Assert.AreEqual(20 * Math.Log10(0.999 / 2.0), result.ReductionDecibels, 0.05);
    }

    /// <summary>
    /// Peaks within the look-ahead of the start or end are where the smoothing has the least
    /// history; the Mac app's first version let a peak on frame 0 through almost unlimited.
    /// </summary>
    [TestMethod]
    public void LimitsPeaksAtTheVeryStartAndEnd()
    {
        var input = Tone(3000);
        input[0] = 2.0f;
        input[15] = -1.8f;
        input[^1] = 1.7f;
        var result = Limit(input);
        Assert.AreEqual(input.Length, result.Output.Count);
        Assert.IsTrue(Loudest(result.Output) <= 0.999f + 1e-6f);
        Assert.AreEqual(0.999f, result.Output[0], 1e-4f);
    }

    [TestMethod]
    public void KeepsTheOverallLevelWhenOnlyAFewPeaksOvershoot()
    {
        // Short overshoots twice a second, like kick drums on a loud master.
        var input = Tone((int)SampleRate * 4);
        for (var beat = 1000; beat < input.Length / 2; beat += (int)(SampleRate / 2))
        {
            for (var frame = beat; frame < beat + 20; frame++)
            {
                input[frame * 2] *= 2.6f;
                input[frame * 2 + 1] *= 2.6f;
            }
        }
        var result = Limit(input);

        static double Rms(IReadOnlyCollection<float> samples) => Math.Sqrt(samples.Sum(s => (double)s * s) / samples.Count);
        var levelChange = 20 * Math.Log10(Rms(result.Output) / Rms(input));
        var turnDown = 20 * Math.Log10(0.999 / Loudest(input));
        Assert.IsTrue(Loudest(result.Output) < 0.999f + 1e-6f);
        Assert.IsTrue(levelChange > -1.0, $"limiting a few peaks must not make the track much quieter ({levelChange:0.00} dB)");
        Assert.IsTrue(turnDown < -2.0, "sanity check: turning the whole track down would have cost more");
    }

    [TestMethod]
    public void ProcessingInChunksGivesTheSameResultAsAllAtOnce()
    {
        var input = Tone(8000);
        input[6001] = -1.7f;
        input[9000] = 1.3f;
        // Decoded buffers always hold whole frames; any whole-frame split must give identical audio.
        var whole = Limit(input).Output;
        CollectionAssert.AreEqual(whole, Limit(input, chunk: 37 * 2).Output);
        CollectionAssert.AreEqual(whole, Limit(input, chunk: 2).Output);
    }
}
