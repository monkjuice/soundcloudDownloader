using System.Buffers.Binary;
using System.Text;

namespace SoundCloudDownloader.Tests;

[TestClass]
public sealed class AiffWriterTests
{
    [TestMethod]
    public void StoresSampleRatesAs80BitExtendedFloats()
    {
        CollectionAssert.AreEqual(new byte[] { 0x40, 0x0E, 0xAC, 0x44, 0, 0, 0, 0, 0, 0 }, AiffWriter.Extended80(44100));
        CollectionAssert.AreEqual(new byte[] { 0x40, 0x0E, 0xBB, 0x80, 0, 0, 0, 0, 0, 0 }, AiffWriter.Extended80(48000));
    }

    [TestMethod]
    public void RoundsAndClampsSamplesTo16Bits()
    {
        Assert.AreEqual((short)0, AiffWriter.Pcm16(0));
        Assert.AreEqual((short)32767, AiffWriter.Pcm16(1));
        Assert.AreEqual((short)-32767, AiffWriter.Pcm16(-1));
        Assert.AreEqual((short)16384, AiffWriter.Pcm16(0.5f));
        Assert.AreEqual((short)32767, AiffWriter.Pcm16(1.5f));
        Assert.AreEqual((short)-32768, AiffWriter.Pcm16(-2));
        Assert.AreEqual((short)0, AiffWriter.Pcm16(float.NaN));
    }

    /// <summary>
    /// The fixture is a near-full-scale square wave in AAC; AVFoundation decodes it to peaks of
    /// +3.8 dBFS, the way loud masters on SoundCloud overshoot. Windows' AAC decoder clamps those
    /// samples to full scale before the app sees them (2026-12-12). Either way the overshoot must be
    /// accounted for: limited, or reported as clipped, and never left on the 16-bit rails.
    /// </summary>
    [TestMethod]
    public async Task LimitsOrReportsOvershootingPeaks()
    {
        using var folder = new TemporaryFolder();
        var destination = folder.File("hot.aiff");

        var conversion = await AiffWriter.ConvertAsync(Fixtures.Path("hot-aac", "mp4"), destination, new TrackMetadata("Hot", "A", null, null), CancellationToken.None);
        Assert.IsTrue(conversion.ClippedSamples > 0 || conversion.GainReductionDecibels < -0.5,
            $"the overshoot must be limited or reported (reduction {conversion.GainReductionDecibels:0.00} dB, {conversion.ClippedSamples} clipped)");
        Assert.AreNotEqual("→ AIFF", TrackDownloader.AiffLabel(conversion), "the row must say what happened to the peaks");

        var aiff = AiffFile.Read(destination);
        var loudest = aiff.Samples.Max(sample => Math.Abs((int)sample));
        Assert.IsTrue(loudest <= 32734, $"no sample may sit on the 16-bit rails ({loudest})");
        Assert.IsTrue(loudest > 32000, $"peaks should be limited to just under full scale ({loudest})");
        Assert.AreEqual(1.0, aiff.Seconds, 0.1);
    }

    /// <summary>
    /// Feeds Media Foundation's own decode of the hot fixture straight into the limiter and reports
    /// in detail if any sample still exceeds the ceiling.
    /// </summary>
    [TestMethod]
    public async Task LimiterCapsWhatMediaFoundationDecodes()
    {
        var (input, output, channels, buffers) = await MediaFoundation.RunAsync(() =>
        {
            PeakLimiter? limiter = null;
            var decoded = new List<float>();
            var limited = new List<float>();
            var formats = new List<string>();
            MediaFoundation.Decode(Fixtures.Path("hot-aac", "mp4"), (samples, format) =>
            {
                limiter ??= new PeakLimiter(format.Channels, format.SampleRate);
                if (formats.Count < 6)
                {
                    formats.Add($"{samples.Length} floats, {format.Channels} ch, {format.SampleRate} Hz");
                }
                decoded.AddRange(samples.ToArray());
                limiter.Process(samples, limited);
            }, CancellationToken.None);
            Assert.IsNotNull(limiter);
            limiter.Finish(limited);
            return (decoded, limited, limiter.Channels, string.Join("; ", formats));
        }, CancellationToken.None);

        Assert.AreEqual(input.Count, output.Count, $"buffers: {buffers}");
        var magnitudes = output.Select(Math.Abs).ToList();
        var loudest = magnitudes.Max();
        if (loudest > 0.999f + 1e-6f)
        {
            var index = magnitudes.IndexOf(loudest);
            var frame = index / channels;
            Assert.Fail($"output {output[index]} at sample {index} (frame {frame}); input frame [{string.Join(", ", input.GetRange(frame * channels, channels))}]; input peak {input.Max(Math.Abs)}; {input.Count} samples; buffers: {buffers}");
        }
    }

    [TestMethod]
    public async Task LeavesTracksWithoutOvershootsAtTheirLevel()
    {
        using var folder = new TemporaryFolder();
        var conversion = await AiffWriter.ConvertAsync(Fixtures.Path("sine-untagged", "mp3"), folder.File("quiet.aiff"), new TrackMetadata("Quiet", "A", null, null), CancellationToken.None);
        Assert.AreEqual(new AiffConversion(0, 0), conversion);
        Assert.AreEqual("→ AIFF", TrackDownloader.AiffLabel(conversion));
    }

    [TestMethod]
    public void LabelsWhatHappenedToThePeaks()
    {
        Assert.AreEqual("→ AIFF", TrackDownloader.AiffLabel(new AiffConversion(-0.01, 0)));
        Assert.AreEqual("→ AIFF, peaks limited by 2.3 dB", TrackDownloader.AiffLabel(new AiffConversion(-2.26, 0)));
        Assert.AreEqual("→ AIFF, 13,706 samples clipped by Windows' decoder", TrackDownloader.AiffLabel(new AiffConversion(-0.01, 13706)));
    }

    [TestMethod]
    public async Task ConvertsHlsFragmentsToATaggedAiff()
    {
        using var folder = new TemporaryFolder();
        var destination = folder.File("song.aiff");
        var metadata = new TrackMetadata("Test Title", "Test Artist", "Test Album", Fixtures.Jpeg());

        await AiffWriter.ConvertAsync(Fixtures.Path("hls-fmp4-sample", "mp4"), destination, metadata, CancellationToken.None);

        var data = File.ReadAllBytes(destination);
        Assert.AreEqual("FORM", Encoding.ASCII.GetString(data, 0, 4));
        Assert.AreEqual("AIFF", Encoding.ASCII.GetString(data, 8, 4));
        Assert.AreEqual(data.Length - 8, (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)));

        var aiff = AiffFile.Read(destination);
        Assert.AreEqual(2.0, aiff.Seconds, 0.1);
        Assert.AreEqual(16, aiff.BitsPerSample);
        Assert.AreEqual(2, aiff.Channels);
        Assert.AreEqual(44100, aiff.SampleRate);
        Assert.AreEqual(aiff.Frames * aiff.Channels, aiff.Samples.Length);

        Assert.IsNotNull(aiff.Id3Tag);
        Assert.AreEqual("Test Title", Id3Tag.Text(aiff.Id3Tag, "TIT2"));
        Assert.AreEqual("Test Artist", Id3Tag.Text(aiff.Id3Tag, "TPE1"));
        Assert.AreEqual("Test Album", Id3Tag.Text(aiff.Id3Tag, "TALB"));
        Assert.IsTrue(Id3Tag.Frames(aiff.Id3Tag).ContainsKey("APIC"));
    }

    [TestMethod]
    public async Task ConvertsMp3ToAiff()
    {
        using var folder = new TemporaryFolder();
        var destination = folder.File("song.aiff");
        // Three text frames and no picture make an odd-length ID3 tag, which needs a pad byte.
        var metadata = new TrackMetadata("Odd", "A", "B", null);
        Assert.AreEqual(1, Id3Writer.Tag(metadata).Length % 2);

        await AiffWriter.ConvertAsync(Fixtures.Path("sine-untagged", "mp3"), destination, metadata, CancellationToken.None);

        var data = File.ReadAllBytes(destination);
        Assert.AreEqual(0, data.Length % 2);
        Assert.AreEqual(data.Length - 8, (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)));
        Assert.AreEqual(1.0, AiffFile.Read(destination).Seconds, 0.15);
    }

    [TestMethod]
    public async Task ReportsFilesWithoutAudio()
    {
        using var folder = new TemporaryFolder();
        var source = folder.File("not-audio.mp3");
        File.WriteAllBytes(source, Encoding.ASCII.GetBytes("This is not an MP3 file at all."));
        await Assert.ThrowsExceptionAsync<AudioFileException>(() =>
            AiffWriter.ConvertAsync(source, folder.File("out.aiff"), new TrackMetadata("X", "Y", null, null), CancellationToken.None));
    }
}
