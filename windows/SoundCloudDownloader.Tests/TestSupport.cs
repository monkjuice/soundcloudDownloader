using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace SoundCloudDownloader.Tests;

static class Fixtures
{
    public static string Path(string name, string extension)
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", $"{name}.{extension}");
        Assert.IsTrue(File.Exists(path), $"Missing fixture {path}");
        return path;
    }

    public static byte[] Jpeg()
    {
        using var bitmap = new Bitmap(8, 8);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.OrangeRed);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Jpeg);
        return stream.ToArray();
    }
}

/// <summary>
/// A fresh folder per test, removed afterwards. Its name has a space, a '#' and a non-ASCII
/// letter, as real download folders may, which Media Foundation has to cope with.
/// </summary>
sealed class TemporaryFolder : IDisposable
{
    public TemporaryFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"SoundCloudDownloader Tests #ü {Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Explorer's property handlers may still hold a file for a moment; %TEMP% gets cleaned anyway.
        }
    }
}

/// <summary>Decodes a file with Media Foundation, the way Windows players read it.</summary>
static class AudioProbe
{
    public sealed record Result(double Seconds, AudioFormat Format, long Samples, float Peak);

    public static Task<Result> DecodeAsync(string path) =>
        MediaFoundation.RunAsync(() =>
        {
            long samples = 0;
            AudioFormat format = default;
            var peak = 0f;
            MediaFoundation.Decode(path, (buffer, bufferFormat) =>
            {
                format = bufferFormat;
                samples += buffer.Length;
                foreach (var sample in buffer)
                {
                    peak = Math.Max(peak, Math.Abs(sample));
                }
            }, CancellationToken.None);
            return new Result(samples / (double)format.Channels / format.SampleRate, format, samples, peak);
        }, CancellationToken.None);
}

/// <summary>Reads back the AIFF files AiffWriter writes.</summary>
static class AiffFile
{
    public sealed record Contents(int Channels, long Frames, int BitsPerSample, double SampleRate, short[] Samples, byte[]? Id3Tag)
    {
        public double Seconds => Frames / SampleRate;
    }

    public static Contents Read(string path)
    {
        var data = File.ReadAllBytes(path);
        Assert.AreEqual("FORM", Encoding.ASCII.GetString(data, 0, 4));
        Assert.AreEqual("AIFF", Encoding.ASCII.GetString(data, 8, 4));
        int channels = 0, bits = 0;
        long frames = 0;
        double rate = 0;
        short[]? samples = null;
        byte[]? id3 = null;
        var offset = 12;
        while (offset + 8 <= data.Length)
        {
            var id = Encoding.ASCII.GetString(data, offset, 4);
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 4));
            var body = data.AsSpan(offset + 8, size);
            switch (id)
            {
                case "COMM":
                    channels = BinaryPrimitives.ReadUInt16BigEndian(body);
                    frames = BinaryPrimitives.ReadUInt32BigEndian(body[2..]);
                    bits = BinaryPrimitives.ReadUInt16BigEndian(body[6..]);
                    rate = Extended80(body[8..18]);
                    break;
                case "SSND":
                    var audio = body[8..];
                    samples = new short[audio.Length / 2];
                    for (var i = 0; i < samples.Length; i++)
                    {
                        samples[i] = BinaryPrimitives.ReadInt16BigEndian(audio[(i * 2)..]);
                    }
                    break;
                case "ID3 ":
                    id3 = body.ToArray();
                    break;
            }
            offset += 8 + size + size % 2;
        }
        Assert.AreEqual(data.Length, offset, "the chunks must cover the whole file");
        Assert.IsNotNull(samples, "no SSND chunk");
        return new Contents(channels, frames, bits, rate, samples, id3);
    }

    static double Extended80(ReadOnlySpan<byte> bytes)
    {
        var exponent = (bytes[0] & 0x7F) << 8 | bytes[1];
        var mantissa = BinaryPrimitives.ReadUInt64BigEndian(bytes[2..]);
        return mantissa * Math.Pow(2, exponent - 16383 - 63);
    }
}

/// <summary>Reads the frames of an ID3v2.3 tag.</summary>
static class Id3Tag
{
    public static Dictionary<string, byte[]> Frames(byte[] tag)
    {
        var frames = new Dictionary<string, byte[]>();
        var end = Math.Min(tag.Length, Id3Writer.AudioStart(tag));
        var offset = 10;
        while (offset + 10 <= end && tag[offset] != 0)
        {
            var id = Encoding.ASCII.GetString(tag, offset, 4);
            var size = BinaryPrimitives.ReadInt32BigEndian(tag.AsSpan(offset + 4));
            frames[id] = tag.AsSpan(offset + 10, size).ToArray();
            offset += 10 + size;
        }
        return frames;
    }

    public static string? Text(byte[] tag, string id)
    {
        if (!Frames(tag).TryGetValue(id, out var body))
        {
            return null;
        }
        Assert.AreEqual(1, body[0], "UTF-16 text expected");
        return Encoding.Unicode.GetString(body, 3, body.Length - 3).TrimEnd('\0');
    }
}

/// <summary>MP4 boxes, for checking what Mp4Tags and Media Foundation wrote.</summary>
static class Mp4Box
{
    public static byte[] Make(string type, params byte[][] parts)
    {
        var content = parts.SelectMany(part => part).ToArray();
        var box = new byte[8 + content.Length];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.Latin1.GetBytes(type, box.AsSpan(4));
        content.CopyTo(box, 8);
        return box;
    }

    /// <summary>The content of the box at <paramref name="path"/> (e.g. "moov/udta/meta/ilst"), or null.</summary>
    public static byte[]? Find(byte[] data, string path)
    {
        var current = data;
        foreach (var type in path.Split('/'))
        {
            var found = Children(current).FirstOrDefault(child => child.Type == type).Content;
            if (found == null)
            {
                return null;
            }
            // meta is a full box: its children start after version and flags.
            current = type == "meta" ? found[4..] : found;
        }
        return current;
    }

    public static IEnumerable<(string Type, byte[] Content)> Children(byte[] data)
    {
        var offset = 0;
        while (offset + 8 <= data.Length)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            if (size < 8 || offset + size > data.Length)
            {
                yield break;
            }
            yield return (Encoding.Latin1.GetString(data, offset + 4, 4), data[(offset + 8)..(offset + size)]);
            offset += size;
        }
    }
}

/// <summary>
/// Tags as Windows itself reads them (Explorer's Details pane, Windows Search): the property
/// system's handlers for MP3 and MP4, independent of this app's tag writers.
/// </summary>
static unsafe class ShellProperties
{
    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    static readonly Guid SummaryFormat = new("f29f85e0-4ff9-1068-ab91-08002b27b3d9");
    static readonly Guid MusicFormat = new("56a3372e-ce9c-11d2-9f0e-006097c686f6");
    static readonly Guid PropertyStoreId = new("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99");
    const ushort StringType = 31; // VT_LPWSTR
    const ushort StringVectorType = 0x1000 | 31; // VT_VECTOR | VT_LPWSTR

    public static string? Title(string path) => ReadString(path, new PropertyKey { FormatId = SummaryFormat, PropertyId = 2 });
    public static string? Artist(string path) => ReadString(path, new PropertyKey { FormatId = MusicFormat, PropertyId = 2 });
    public static string? Album(string path) => ReadString(path, new PropertyKey { FormatId = MusicFormat, PropertyId = 4 });

    static string? ReadString(string path, PropertyKey key)
    {
        CoInitializeEx(IntPtr.Zero, 0);
        var iid = PropertyStoreId;
        Marshal.ThrowExceptionForHR(SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var store));
        var value = stackalloc byte[32]; // PROPVARIANT is 24 bytes on x64
        new Span<byte>(value, 32).Clear();
        try
        {
            // IPropertyStore::GetValue
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, PropertyKey*, byte*, int>)(*(void***)store)[5])(store, &key, value));
            try
            {
                var type = *(ushort*)value;
                if (type == StringType)
                {
                    return Marshal.PtrToStringUni(*(IntPtr*)(value + 8));
                }
                if (type == StringVectorType && *(uint*)(value + 8) > 0)
                {
                    return Marshal.PtrToStringUni(**(IntPtr**)(value + 8 + IntPtr.Size));
                }
                return null;
            }
            finally
            {
                PropVariantClear(value);
            }
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)store)[2])(store);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid iid, out IntPtr store);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(byte* value);

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(IntPtr reserved, uint coInit);
}
