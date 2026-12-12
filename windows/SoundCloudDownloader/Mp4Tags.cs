using System.Buffers.Binary;
using System.Text;

namespace SoundCloudDownloader;

/// <summary>
/// Adds iTunes-style tags (moov/udta/meta/ilst: title, artist, album, cover) to a regular MP4
/// file, the layout Explorer, rekordbox and AVFoundation read. Media Foundation writes the audio
/// but has no API for these tags.
/// </summary>
static class Mp4Tags
{
    const int DataTypeUtf8 = 1;
    const int DataTypeJpeg = 13;
    const int DataTypePng = 14;

    /// <summary>
    /// The file with the tags in its movie box. A udta box already there is replaced. When the movie
    /// box comes before the audio, the audio moves by the size difference, so the chunk offsets are
    /// moved with it.
    /// </summary>
    public static byte[] WithTags(byte[] file, TrackMetadata metadata)
    {
        var topLevel = Boxes(file, 0, file.Length).ToList();
        var moov = topLevel.FirstOrDefault(box => box.Type == "moov");
        if (moov.Type == null)
        {
            throw new AudioFileException("The .m4a file has no movie box to put the tags in.");
        }

        var children = new List<byte>();
        foreach (var child in Boxes(file, moov.ContentStart, moov.End))
        {
            if (child.Type != "udta")
            {
                children.AddRange(file.AsSpan(child.Start, child.End - child.Start).ToArray());
            }
        }
        children.AddRange(UserData(metadata));
        var newMoov = Box("moov", children.ToArray());

        var delta = newMoov.Length - (moov.End - moov.Start);
        if (topLevel.Any(box => box.Type == "mdat" && box.Start > moov.Start))
        {
            ShiftChunkOffsets(newMoov, delta);
        }

        var result = new byte[file.Length + delta];
        file.AsSpan(0, moov.Start).CopyTo(result);
        newMoov.CopyTo(result, moov.Start);
        file.AsSpan(moov.End).CopyTo(result.AsSpan(moov.Start + newMoov.Length));
        return result;
    }

    static byte[] UserData(TrackMetadata metadata)
    {
        var items = new List<byte>();
        items.AddRange(TextItem("©nam", metadata.Title));
        items.AddRange(TextItem("©ART", metadata.Artist));
        if (metadata.Album is { } album)
        {
            items.AddRange(TextItem("©alb", album));
        }
        if (metadata.Artwork is { } artwork)
        {
            items.AddRange(Box("covr", Data(ImageKind.IsPng(artwork) ? DataTypePng : DataTypeJpeg, artwork)));
        }

        // hdlr: version/flags, pre_defined, handler "mdir", reserved ("appl", 0, 0), empty name.
        var handler = new byte[4 + 4 + 4 + 12 + 1];
        Encoding.ASCII.GetBytes("mdir", handler.AsSpan(8));
        Encoding.ASCII.GetBytes("appl", handler.AsSpan(12));
        var meta = new List<byte> { 0, 0, 0, 0 }; // meta is a full box: version and flags
        meta.AddRange(Box("hdlr", handler));
        meta.AddRange(Box("ilst", items.ToArray()));
        return Box("udta", Box("meta", meta.ToArray()));
    }

    static byte[] TextItem(string type, string value) => Box(type, Data(DataTypeUtf8, Encoding.UTF8.GetBytes(value)));

    static byte[] Data(int dataType, byte[] value)
    {
        var body = new byte[8 + value.Length];
        BinaryPrimitives.WriteInt32BigEndian(body, dataType); // version 0 + type
        // Bytes 4-7: locale, 0.
        value.CopyTo(body, 8);
        return Box("data", body);
    }

    static byte[] Box(string type, byte[] content)
    {
        var box = new byte[8 + content.Length];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        Encoding.Latin1.GetBytes(type, box.AsSpan(4)); // "©nam" is 0xA9 'n' 'a' 'm'
        content.CopyTo(box, 8);
        return box;
    }

    /// <summary>Adds <paramref name="delta"/> to every chunk offset (stco, co64) in a moov box, in place.</summary>
    static void ShiftChunkOffsets(byte[] moov, int delta)
    {
        foreach (var trak in Boxes(moov, 8, moov.Length).Where(box => box.Type == "trak"))
        foreach (var mdia in Boxes(moov, trak.ContentStart, trak.End).Where(box => box.Type == "mdia"))
        foreach (var minf in Boxes(moov, mdia.ContentStart, mdia.End).Where(box => box.Type == "minf"))
        foreach (var stbl in Boxes(moov, minf.ContentStart, minf.End).Where(box => box.Type == "stbl"))
        foreach (var table in Boxes(moov, stbl.ContentStart, stbl.End))
        {
            if (table.Type is not ("stco" or "co64"))
            {
                continue;
            }
            var entrySize = table.Type == "stco" ? 4 : 8;
            var count = BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(table.ContentStart + 4));
            if (table.ContentStart + 8 + count * (long)entrySize > table.End)
            {
                throw new AudioFileException("The .m4a file's chunk table is damaged.");
            }
            for (var i = 0; i < count; i++)
            {
                var entry = moov.AsSpan(table.ContentStart + 8 + i * entrySize, entrySize);
                if (entrySize == 4)
                {
                    var shifted = BinaryPrimitives.ReadUInt32BigEndian(entry) + (long)delta;
                    if (shifted is < 0 or > uint.MaxValue)
                    {
                        throw new AudioFileException("The .m4a file is too large to tag.");
                    }
                    BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)shifted);
                }
                else
                {
                    BinaryPrimitives.WriteUInt64BigEndian(entry, (ulong)((long)BinaryPrimitives.ReadUInt64BigEndian(entry) + delta));
                }
            }
        }
    }

    readonly record struct BoxRange(string Type, int Start, int ContentStart, int End);

    /// <summary>The boxes between <paramref name="start"/> and <paramref name="end"/>, without descending into them.</summary>
    static IEnumerable<BoxRange> Boxes(byte[] data, int start, int end)
    {
        var offset = start;
        while (offset + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            var type = Encoding.Latin1.GetString(data, offset + 4, 4);
            var header = 8;
            if (size == 1)
            {
                if (offset + 16 > end)
                {
                    break;
                }
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset + 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - offset; // extends to the end
            }
            if (size < header || offset + size > end)
            {
                throw new AudioFileException("The .m4a file is damaged.");
            }
            yield return new BoxRange(type, offset, offset + header, (int)(offset + size));
            offset += (int)size;
        }
    }
}
