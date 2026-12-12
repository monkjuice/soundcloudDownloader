using System.Buffers.Binary;
using System.Runtime.InteropServices; // CollectionsMarshal

namespace SoundCloudDownloader;

/// <param name="GainReductionDecibels">The deepest reduction the limiter applied, in dB (0 when nothing overshot).</param>
/// <param name="ClippedSamples">Decoded samples at or beyond full scale: Windows' decoders clamp overshoots there.</param>
readonly record struct AiffConversion(double GainReductionDecibels, long ClippedSamples);

/// <summary>
/// Decodes a downloaded stream (AAC or MP3) to 16-bit PCM and writes it as an AIFF file with an
/// ID3 chunk for the tags. AIFF is what DJ software and every Pioneer CDJ generation read, and it
/// keeps tags and artwork (WAV tags are poorly supported).
/// </summary>
/// <remarks>
/// Loud masters decode to peaks above full scale: lossy coding overshoots, and a track measured
/// on 2026-11-27 peaked at +2.3 dBFS. A 16-bit file can't hold those peaks, so a plain conversion
/// clips every one of them, and turning the whole track down makes it audibly quieter. The samples
/// therefore pass through <see cref="PeakLimiter"/>, which lowers the level only around the peaks.
///
/// Unlike AVFoundation, Windows' own AAC and MP3 decoders clamp their float output to ±1.0
/// (measured on Windows 11 23H2, 2026-12-12), so on Windows the overshoot is already clipped when
/// the limiter sees it. Those samples are counted, so the app can say so instead of hiding it.
/// </remarks>
static class AiffWriter
{
    /// <summary>FORM header + COMM chunk + SSND chunk header.</summary>
    public const int HeaderSize = 12 + 26 + 16;

    public static Task<AiffConversion> ConvertAsync(string source, string destination, TrackMetadata metadata, CancellationToken cancellation) =>
        MediaFoundation.RunAsync(() => Convert(source, destination, metadata, cancellation), cancellation);

    static AiffConversion Convert(string source, string destination, TrackMetadata metadata, CancellationToken cancellation)
    {
        using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        // The header's sizes are only known at the end; reserve its space and fill it in last.
        file.Write(new byte[HeaderSize]);

        long dataBytes = 0;
        var bytes = Array.Empty<byte>();
        void Write(List<float> samples)
        {
            var span = CollectionsMarshal.AsSpan(samples);
            if (bytes.Length < span.Length * 2)
            {
                bytes = new byte[span.Length * 2];
            }
            for (var i = 0; i < span.Length; i++)
            {
                BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(i * 2), Pcm16(span[i]));
            }
            file.Write(bytes, 0, span.Length * 2);
            dataBytes += span.Length * 2;
        }

        PeakLimiter? limiter = null;
        var sampleRate = 0.0;
        long clipped = 0;
        var limited = new List<float>();
        MediaFoundation.Decode(source, (samples, format) =>
        {
            if (limiter == null)
            {
                limiter = new PeakLimiter(format.Channels, format.SampleRate);
                sampleRate = format.SampleRate;
            }
            foreach (var sample in samples)
            {
                if (Math.Abs(sample) >= 1f)
                {
                    clipped += 1;
                }
            }
            limited.Clear();
            limiter.Process(samples, limited);
            Write(limited);
        }, cancellation);
        if (limiter == null)
        {
            throw AudioFileException.NoAudio();
        }
        limited.Clear();
        limiter.Finish(limited);
        Write(limited);
        if (dataBytes == 0)
        {
            throw AudioFileException.NoAudio();
        }

        // Chunks must have an even length; the pad byte isn't counted in the chunk's own size.
        var tag = Id3Writer.Tag(metadata);
        var id3Chunk = new byte[8 + tag.Length + tag.Length % 2];
        "ID3 "u8.CopyTo(id3Chunk);
        BinaryPrimitives.WriteInt32BigEndian(id3Chunk.AsSpan(4), tag.Length);
        tag.CopyTo(id3Chunk, 8);
        file.Write(id3Chunk);

        var formSize = HeaderSize - 8 + dataBytes + id3Chunk.Length;
        if (formSize > uint.MaxValue)
        {
            throw AudioFileException.TooLong();
        }
        file.Position = 0;
        file.Write(Header(formSize, limiter.Channels, dataBytes / (limiter.Channels * 2), sampleRate, dataBytes));
        return new AiffConversion(limiter.GainReductionDecibels, clipped);
    }

    /// <summary>Rounds a float sample to 16 bits; anything out of range is clamped rather than wrapped.</summary>
    public static short Pcm16(float sample)
    {
        if (!float.IsFinite(sample))
        {
            return 0;
        }
        var scaled = MathF.Round(sample * 32767, MidpointRounding.AwayFromZero);
        return (short)Math.Clamp(scaled, -32768, 32767);
    }

    public static byte[] Header(long formSize, int channels, long frames, double sampleRate, long dataBytes)
    {
        var header = new byte[HeaderSize];
        var span = header.AsSpan();
        "FORM"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)formSize);
        "AIFF"u8.CopyTo(span[8..]);
        "COMM"u8.CopyTo(span[12..]);
        BinaryPrimitives.WriteUInt32BigEndian(span[16..], 18);
        BinaryPrimitives.WriteUInt16BigEndian(span[20..], (ushort)channels);
        BinaryPrimitives.WriteUInt32BigEndian(span[22..], (uint)frames);
        BinaryPrimitives.WriteUInt16BigEndian(span[26..], 16); // bits per sample
        Extended80(sampleRate).CopyTo(span[28..]);
        "SSND"u8.CopyTo(span[38..]);
        BinaryPrimitives.WriteUInt32BigEndian(span[42..], (uint)(8 + dataBytes));
        // Bytes 46-53: offset and block size, both 0.
        return header;
    }

    /// <summary>AIFF stores the sample rate as an 80-bit IEEE 754 extended-precision number.</summary>
    public static byte[] Extended80(double value)
    {
        var mantissa = (ulong)Math.Max(0, Math.Round(value, MidpointRounding.AwayFromZero));
        var bytes = new byte[10];
        if (mantissa == 0)
        {
            return bytes;
        }
        var exponent = 16383 + 63;
        while ((mantissa & (1UL << 63)) == 0)
        {
            mantissa <<= 1;
            exponent -= 1;
        }
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)exponent);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(2), mantissa);
        return bytes;
    }
}
