using System.Buffers.Binary;
using System.Text;

namespace SoundCloudDownloader.Tests;

[TestClass]
public sealed class Id3WriterTests
{
    [TestMethod]
    public void TagHasAnId3v23HeaderWithTheRightSize()
    {
        var tag = Id3Writer.Tag(new TrackMetadata("Tïtle ☂", "Ärtist", null, null));
        CollectionAssert.AreEqual(new byte[] { 0x49, 0x44, 0x33, 3, 0 }, tag[..5]);
        // The synchsafe size in the header must cover exactly the frames that follow it.
        Assert.AreEqual(tag.Length, Id3Writer.AudioStart(tag));
        Assert.AreEqual("Tïtle ☂", Id3Tag.Text(tag, "TIT2"));
    }

    [TestMethod]
    public void ReplacesAnExistingTagAndKeepsTheAudioIntact()
    {
        using var folder = new TemporaryFolder();
        var audio = new byte[] { 0xFF, 0xFB, 0x90, 0x64, 1, 2, 3, 4 };
        var source = folder.File("old.mp3");
        File.WriteAllBytes(source, Id3Writer.Tag(new TrackMetadata("Old", "Old", null, null)).Concat(audio).ToArray());

        var destination = folder.File("new.mp3");
        Id3Writer.Write(source, destination, new TrackMetadata("New", "Someone", "Set", null));

        var result = File.ReadAllBytes(destination);
        CollectionAssert.AreEqual(audio, result[Id3Writer.AudioStart(result)..]);
        Assert.AreEqual(-1, result.AsSpan().IndexOf(Encoding.Unicode.GetBytes("Old")));
    }

    [TestMethod]
    public async Task WindowsReadsTheWrittenTags()
    {
        using var folder = new TemporaryFolder();
        var destination = folder.File("tagged.mp3");
        Id3Writer.Write(Fixtures.Path("sine-untagged", "mp3"), destination, new TrackMetadata("Test Title", "Test Artist", "Test Album", Fixtures.Jpeg()));

        Assert.AreEqual("Test Title", ShellProperties.Title(destination));
        Assert.AreEqual("Test Artist", ShellProperties.Artist(destination));
        Assert.AreEqual("Test Album", ShellProperties.Album(destination));
        Assert.IsTrue(Id3Tag.Frames(File.ReadAllBytes(destination)).ContainsKey("APIC"));
        Assert.AreEqual(1.0, (await AudioProbe.DecodeAsync(destination)).Seconds, 0.15);
    }
}

[TestClass]
public sealed class M4aWriterTests
{
    /// <summary>
    /// The fixture is what the app assembles from SoundCloud's AAC streams: an HLS init segment
    /// followed by its fMP4 fragments (2 s of a sine tone, made with ffmpeg).
    /// </summary>
    [TestMethod]
    public async Task TurnsConcatenatedHlsFragmentsIntoATaggedM4a()
    {
        using var folder = new TemporaryFolder();
        var destination = folder.File("song.m4a");
        var metadata = new TrackMetadata("Test Title", "Test Artist", "Test Album", Fixtures.Jpeg());

        await M4aWriter.ExportAsync(Fixtures.Path("hls-fmp4-sample", "mp4"), destination, metadata, CancellationToken.None);

        Assert.AreEqual(2.0, (await AudioProbe.DecodeAsync(destination)).Seconds, 0.1);
        Assert.AreEqual("Test Title", ShellProperties.Title(destination));
        Assert.AreEqual("Test Artist", ShellProperties.Artist(destination));
        Assert.AreEqual("Test Album", ShellProperties.Album(destination));

        var data = File.ReadAllBytes(destination);
        Assert.IsNotNull(Mp4Box.Find(data, "moov/udta/meta/ilst/covr"), "cover art");
        // A regular MP4 now, not a fragmented one, and nothing left over next to it.
        Assert.AreEqual(-1, data.AsSpan().IndexOf("moof"u8));
        CollectionAssert.AreEqual(new[] { "song.m4a" }, Directory.GetFiles(folder.Path).Select(Path.GetFileName).ToArray());
    }
}

[TestClass]
public sealed class Mp4TagsTests
{
    static readonly byte[] Audio = "AUDIO DATA"u8.ToArray();

    static byte[] ChunkOffsets(uint offset)
    {
        var stco = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(stco.AsSpan(4), 1); // one entry
        BinaryPrimitives.WriteUInt32BigEndian(stco.AsSpan(8), offset);
        return Mp4Box.Make("stco", stco);
    }

    static byte[] Movie(uint chunkOffset, params byte[][] extra)
    {
        var track = Mp4Box.Make("trak", Mp4Box.Make("mdia", Mp4Box.Make("minf", Mp4Box.Make("stbl", ChunkOffsets(chunkOffset)))));
        return Mp4Box.Make("moov", new[] { track }.Concat(extra).ToArray());
    }

    static uint ChunkOffset(byte[] file) =>
        BinaryPrimitives.ReadUInt32BigEndian(Mp4Box.Find(file, "moov/trak/mdia/minf/stbl/stco")!.AsSpan(8));

    static string? TextItem(byte[] file, string type)
    {
        var data = Mp4Box.Find(file, $"moov/udta/meta/ilst/{type}/data");
        return data == null ? null : Encoding.UTF8.GetString(data, 8, data.Length - 8);
    }

    [TestMethod]
    public void MovesChunkOffsetsWhenTheMovieComesBeforeTheAudio()
    {
        var ftyp = Mp4Box.Make("ftyp", "M4A "u8.ToArray(), new byte[4]);
        var placeholder = Movie(0);
        var movie = Movie((uint)(ftyp.Length + placeholder.Length + 8));
        var file = ftyp.Concat(movie).Concat(Mp4Box.Make("mdat", Audio)).ToArray();
        Assert.IsTrue(file.AsSpan((int)ChunkOffset(file)).StartsWith(Audio), "test setup");

        var tagged = Mp4Tags.WithTags(file, new TrackMetadata("Title", "Artist", "Album", Fixtures.Jpeg()));

        Assert.IsTrue(tagged.Length > file.Length);
        Assert.IsTrue(tagged.AsSpan((int)ChunkOffset(tagged)).StartsWith(Audio), "the chunk offset must still point at the audio");
        Assert.AreEqual("Title", TextItem(tagged, "©nam"));
        Assert.AreEqual("Artist", TextItem(tagged, "©ART"));
        Assert.AreEqual("Album", TextItem(tagged, "©alb"));
    }

    [TestMethod]
    public void LeavesChunkOffsetsWhenTheAudioComesFirst()
    {
        var ftyp = Mp4Box.Make("ftyp", "M4A "u8.ToArray(), new byte[4]);
        var mdat = Mp4Box.Make("mdat", Audio);
        var file = ftyp.Concat(mdat).Concat(Movie((uint)(ftyp.Length + 8))).ToArray();

        var tagged = Mp4Tags.WithTags(file, new TrackMetadata("Title", "Artist", null, null));

        Assert.IsTrue(tagged.AsSpan((int)ChunkOffset(tagged)).StartsWith(Audio));
        Assert.IsNull(Mp4Box.Find(tagged, "moov/udta/meta/ilst/©alb"), "no album item without an album");
    }

    [TestMethod]
    public void ReplacesExistingUserData()
    {
        var ftyp = Mp4Box.Make("ftyp", "M4A "u8.ToArray(), new byte[4]);
        var mdat = Mp4Box.Make("mdat", Audio);
        var file = ftyp.Concat(mdat).Concat(Movie((uint)(ftyp.Length + 8), Mp4Box.Make("udta", Mp4Box.Make("XXXX", new byte[3])))).ToArray();

        var tagged = Mp4Tags.WithTags(file, new TrackMetadata("Title", "Artist", null, null));

        var userData = Mp4Box.Children(Mp4Box.Find(tagged, "moov")!).Where(child => child.Type == "udta").ToList();
        Assert.AreEqual(1, userData.Count);
        Assert.AreEqual("Title", TextItem(tagged, "©nam"));
    }
}
