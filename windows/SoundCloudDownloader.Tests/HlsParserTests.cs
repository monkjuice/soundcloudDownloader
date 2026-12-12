namespace SoundCloudDownloader.Tests;

[TestClass]
public sealed class HlsParserTests
{
    static readonly Uri Base = new("https://cdn.example/aac_160k/abc/playlist.m3u8?expires=1");

    [TestMethod]
    public void ParsesAFragmentedMp4Playlist()
    {
        var text = """
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:10
            #EXT-X-PLAYLIST-TYPE:VOD
            #EXT-X-MAP:URI="https://cdn.example/aac_160k/abc/init.mp4?expires=1&Policy=a~b_&Signature=x,y"
            #EXTINF:10.007800,
            https://cdn.example/aac_160k/abc/data000.m4s?expires=1
            #EXTINF:7.597324,
            data001.m4s
            #EXT-X-ENDLIST
            """;
        var playlist = HlsParser.ParseMedia(text, Base);
        Assert.AreEqual("https://cdn.example/aac_160k/abc/init.mp4?expires=1&Policy=a~b_&Signature=x,y", playlist.InitSegment?.AbsoluteUri);
        CollectionAssert.AreEqual(
            new[] { "https://cdn.example/aac_160k/abc/data000.m4s?expires=1", "https://cdn.example/aac_160k/abc/data001.m4s" },
            playlist.Segments.Select(url => url.AbsoluteUri).ToArray());
        Assert.IsFalse(playlist.IsEncrypted);
    }

    [TestMethod]
    public void HandlesWindowsLineEndings()
    {
        var playlist = HlsParser.ParseMedia("#EXTM3U\r\n#EXTINF:2.0,\r\na.mp3\r\n#EXTINF:2.0,\r\nb.mp3\r\n", Base);
        CollectionAssert.AreEqual(new[] { "a.mp3", "b.mp3" }, playlist.Segments.Select(url => Path.GetFileName(url.AbsolutePath)).ToArray());
        Assert.IsNull(playlist.InitSegment);
    }

    [TestMethod]
    public void DetectsEncryptedStreams()
    {
        Assert.IsTrue(HlsParser.ParseMedia("#EXT-X-KEY:METHOD=AES-128,URI=\"key\"\nseg.ts", Base).IsEncrypted);
        Assert.IsFalse(HlsParser.ParseMedia("#EXT-X-KEY:METHOD=NONE\nseg.ts", Base).IsEncrypted);
    }

    [TestMethod]
    public void PicksTheHighestBandwidthVariant()
    {
        var master = """
            #EXTM3U
            #EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=999999,BANDWIDTH=64000,CODECS="mp4a.40.2"
            low/playlist.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=160000,CODECS="mp4a.40.2"
            high/playlist.m3u8
            """;
        Assert.IsTrue(HlsParser.IsMasterPlaylist(master));
        Assert.AreEqual("https://cdn.example/aac_160k/abc/high/playlist.m3u8", HlsParser.BestVariant(master, Base)?.AbsoluteUri);
    }

    [TestMethod]
    public void ReadsQuotedAndBareAttributes()
    {
        const string line = "#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=1,BANDWIDTH=128000,CODECS=\"mp4a.40.2,opus\"";
        Assert.AreEqual("128000", HlsParser.Attribute("BANDWIDTH", line));
        Assert.AreEqual("mp4a.40.2,opus", HlsParser.Attribute("CODECS", line));
        Assert.IsNull(HlsParser.Attribute("URI", line));
    }
}
