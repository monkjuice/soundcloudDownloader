using System.Buffers.Binary;
using System.Text;

namespace SoundCloudDownloader;

sealed record TrackMetadata(string Title, string Artist, string? Album, byte[]? Artwork);

/// <summary>A problem reading or writing an audio file, with a message for the person using the app.</summary>
sealed class AudioFileException : Exception
{
    public AudioFileException(string message) : base(message)
    {
    }

    public static AudioFileException NoAudio() => new("The download contains no audio Windows can read.");
    public static AudioFileException TooLong() => new("The track is too long for an AIFF file (over 4 GB).");
}

/// <summary>
/// Writes an ID3v2.3 tag (title, artist, album, cover) in front of MP3 audio. v2.3 rather than
/// v2.4 because it is what Explorer, rekordbox and most players read most reliably.
/// </summary>
static class Id3Writer
{
    public static void Write(string source, string destination, TrackMetadata metadata)
    {
        var audio = File.ReadAllBytes(source);
        using var file = new FileStream(destination, FileMode.Create, FileAccess.Write);
        file.Write(Tag(metadata));
        file.Write(audio.AsSpan(AudioStart(audio)));
    }

    public static byte[] Tag(TrackMetadata metadata)
    {
        var frames = new List<byte>();
        frames.AddRange(TextFrame("TIT2", metadata.Title));
        frames.AddRange(TextFrame("TPE1", metadata.Artist));
        if (metadata.Album is { } album)
        {
            frames.AddRange(TextFrame("TALB", album));
        }
        if (metadata.Artwork is { } artwork)
        {
            frames.AddRange(PictureFrame(artwork));
        }
        var tag = new List<byte>(10 + frames.Count);
        tag.AddRange("ID3"u8.ToArray());
        tag.AddRange(new byte[] { 3, 0, 0 }); // version 2.3.0, no flags
        tag.AddRange(Synchsafe(frames.Count));
        tag.AddRange(frames);
        return tag.ToArray();
    }

    /// <summary>Offset of the first audio byte, skipping an ID3v2 tag the file may already carry.</summary>
    public static int AudioStart(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10 || data[0] != 0x49 || data[1] != 0x44 || data[2] != 0x33)
        {
            return 0;
        }
        var size = (data[6] & 0x7F) << 21 | (data[7] & 0x7F) << 14 | (data[8] & 0x7F) << 7 | (data[9] & 0x7F);
        var footer = (data[5] & 0x10) != 0 ? 10 : 0;
        return Math.Min(10 + size + footer, data.Length);
    }

    public static byte[] Synchsafe(int value) =>
        new[] { (byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F) };

    static byte[] TextFrame(string id, string text)
    {
        var body = new List<byte> { 0x01, 0xFF, 0xFE }; // UTF-16 with a little-endian byte order mark
        body.AddRange(Encoding.Unicode.GetBytes(text));
        body.AddRange(new byte[] { 0, 0 });
        return Frame(id, body);
    }

    static byte[] PictureFrame(byte[] image)
    {
        var body = new List<byte> { 0x00 }; // ISO-8859-1 description
        body.AddRange(Encoding.ASCII.GetBytes(ImageKind.MimeType(image)));
        body.AddRange(new byte[] { 0x00, 0x03, 0x00 }); // end of MIME type, "front cover", empty description
        body.AddRange(image);
        return Frame("APIC", body);
    }

    static byte[] Frame(string id, List<byte> body)
    {
        var frame = new byte[10 + body.Count];
        Encoding.ASCII.GetBytes(id, frame);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), body.Count);
        // Bytes 8-9: frame flags, none.
        body.CopyTo(frame, 10);
        return frame;
    }
}

/// <summary>
/// Rewrites AAC audio into a regular .m4a with iTunes-style tags. SoundCloud's AAC arrives as
/// HLS fragments (a fragmented MP4); Media Foundation turns that into an ordinary file that
/// Explorer, rekordbox and every player handle, without re-encoding, and <see cref="Mp4Tags"/> adds the tags.
/// </summary>
static class M4aWriter
{
    public static async Task ExportAsync(string source, string destination, TrackMetadata metadata, CancellationToken cancellation)
    {
        // Media Foundation picks the container by the file name, so the remux gets a name of its own.
        var remuxed = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $"remux-{Guid.NewGuid():N}.m4a");
        try
        {
            await MediaFoundation.RunAsync(() =>
            {
                MediaFoundation.RemuxToMp4(source, remuxed, cancellation);
                return true;
            }, cancellation).ConfigureAwait(false);
            var tagged = Mp4Tags.WithTags(await File.ReadAllBytesAsync(remuxed, cancellation).ConfigureAwait(false), metadata);
            await File.WriteAllBytesAsync(destination, tagged, cancellation).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(remuxed); // no error if it was never created
        }
    }
}

static class ImageKind
{
    public static bool IsPng(byte[] data) => data.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 });

    public static string MimeType(byte[] data) => IsPng(data) ? "image/png" : "image/jpeg";
}
