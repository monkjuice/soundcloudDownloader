using System.Text;

namespace SoundCloudDownloader.Tests;

/// <summary>The JSON mirrors what api-v2.soundcloud.com returned in November 2026.</summary>
[TestClass]
public sealed class StreamSelectorTests
{
    static SCTrack Track(string transcodings, string policy = "ALLOW") =>
        SCJson.Decode<SCTrack>(Encoding.UTF8.GetBytes($$$"""{"id": 1, "title": "Song", "policy": "{{{policy}}}", "media": {"transcodings": [{{{transcodings}}}]}}"""));

    const string Aac160 = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/b/stream/hls", "preset": "aac_160k", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}""";
    const string Aac96 = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/a/stream/hls", "preset": "aac_96k", "snipped": false, "quality": "lq", "format": {"protocol": "hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}""";
    const string Abr = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/c/stream/hls", "preset": "abr_sq", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mpegurl"}}""";
    const string Mp3Hls = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/d/stream/hls", "preset": "mp3_0_0", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mpeg"}}""";
    const string Mp3Progressive = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/d/stream/progressive", "preset": "mp3_0_0", "snipped": false, "quality": "sq", "format": {"protocol": "progressive", "mime_type": "audio/mpeg"}}""";
    const string Opus = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/e/stream/hls", "preset": "opus_0_0", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/ogg; codecs=\"opus\""}}""";
    const string Preview = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/f/preview/hls", "preset": "mp3_0_0", "snipped": true, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mpeg"}}""";
    const string Drm = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/g/stream/ctr-encrypted-hls", "preset": "aac_160k", "snipped": false, "quality": "sq", "format": {"protocol": "ctr-encrypted-hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}""";

    [TestMethod]
    public void PrefersAac160AndSkipsTheAdaptivePlaylist()
    {
        var candidates = StreamSelector.Candidates(Track(string.Join(",", Aac96, Abr, Aac160)));
        CollectionAssert.AreEqual(new[] { "AAC 160 kbps", "AAC 96 kbps" }, candidates.Select(c => c.Label).ToArray());
        Assert.AreEqual(AudioCodec.Aac, candidates[0].Codec);
        Assert.IsTrue(candidates[0].IsHls);
    }

    [TestMethod]
    public void PrefersTheHqStreamASignedInAccountGets()
    {
        // What a signed-in SoundCloud Go account was offered in December 2026, in this order.
        const string Aac256 = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/h/stream/hls", "preset": "aac_256k", "snipped": false, "quality": "hq", "format": {"protocol": "hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}""";
        const string AbrHq = """{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/i/stream/hls", "preset": "abr_hq", "snipped": false, "quality": "hq", "format": {"protocol": "hls", "mime_type": "audio/mpegurl"}}""";
        var candidates = StreamSelector.Candidates(Track(string.Join(",", Aac256, AbrHq, Aac160, Aac96, Abr)));
        CollectionAssert.AreEqual(new[] { "AAC 256 kbps", "AAC 160 kbps", "AAC 96 kbps" }, candidates.Select(c => c.Label).ToArray());
    }

    [TestMethod]
    public void PrefersTheSingleFileDownloadWhenQualityIsEqual()
    {
        var candidates = StreamSelector.Candidates(Track(string.Join(",", Mp3Hls, Mp3Progressive)));
        Assert.AreEqual(2, candidates.Count);
        Assert.IsFalse(candidates[0].IsHls);
        Assert.AreEqual("MP3 128 kbps", candidates[0].Label);
    }

    [TestMethod]
    public void RanksMp3AboveOpus()
    {
        var candidates = StreamSelector.Candidates(Track(string.Join(",", Opus, Mp3Hls)));
        CollectionAssert.AreEqual(new[] { AudioCodec.Mp3, AudioCodec.Opus }, candidates.Select(c => c.Codec).ToArray());
        Assert.AreEqual(64, candidates[^1].Kbps);
    }

    [TestMethod]
    public void ExplainsPreviewOnlyTracks()
    {
        var previewOnly = Track(Preview);
        Assert.AreEqual(0, StreamSelector.Candidates(previewOnly).Count);
        StringAssert.Contains(StreamSelector.UnavailableReason(previewOnly), "30-second preview");
    }

    [TestMethod]
    public void ExplainsDrmOnlyTracks()
    {
        var protectedTrack = Track(Drm);
        Assert.AreEqual(0, StreamSelector.Candidates(protectedTrack).Count);
        StringAssert.Contains(StreamSelector.UnavailableReason(protectedTrack), "DRM");
    }

    [TestMethod]
    public void ExplainsRegionBlockedTracks()
    {
        StringAssert.Contains(StreamSelector.UnavailableReason(Track("", policy: "BLOCK")), "country");
    }
}

[TestClass]
public sealed class ModelDecodingTests
{
    [TestMethod]
    public void DecodesPlaylistWithStubTracks()
    {
        var json = """
            {"kind": "playlist", "id": 1524158182, "title": "out of spite", "secret_token": null,
             "tracks": [
               {"id": 1378985008, "kind": "track", "title": "crackshot", "artwork_url": "https://i1.sndcdn.com/artworks-x-large.jpg",
                "user": {"id": 1, "username": "Levi Ryan", "avatar_url": null}, "publisher_metadata": {"artist": "Levi Ryan"},
                "media": {"transcodings": []}, "purchase_url": "https://xxiii.bandcamp.com", "purchase_title": "support"},
               {"id": 1378976746, "kind": "track", "monetization_model": "NOT_APPLICABLE", "policy": "ALLOW", "purchase_url": "javascript:alert(1)"}
             ]}
            """;
        var playlist = SCJson.Decode<SCPlaylist>(Encoding.UTF8.GetBytes(json));
        Assert.AreEqual(1524158182L, playlist.Id);
        Assert.AreEqual(2, playlist.Tracks?.Count);
        var first = playlist.Tracks![0];
        var second = playlist.Tracks[1];
        Assert.IsNotNull(first.Media);
        Assert.IsNull(second.Media);
        Assert.AreEqual("Levi Ryan", first.DisplayArtist);
        Assert.AreEqual("https://i1.sndcdn.com/artworks-x-t500x500.jpg", first.ArtworkUrlFor("t500x500")?.AbsoluteUri);
        Assert.AreEqual("Track 1378976746", second.DisplayTitle);
        Assert.AreEqual("https://xxiii.bandcamp.com/", first.PurchasePageUrl?.AbsoluteUri);
        Assert.IsNull(second.PurchasePageUrl);
    }

    [TestMethod]
    public void DecodesSystemPlaylistsWithStringIds()
    {
        var json = """{"kind": "system-playlist", "id": "soundcloud:system-playlists:weekly", "title": "Weekly", "tracks": []}""";
        var playlist = SCJson.Decode<SCPlaylist>(Encoding.UTF8.GetBytes(json));
        Assert.IsNull(playlist.Id);
        Assert.AreEqual("Weekly", playlist.Title);
    }

    [TestMethod]
    public void ReportsRepliesItDoesNotUnderstand()
    {
        var error = Assert.ThrowsException<SCException>(() => SCJson.Decode<SCTrack>(Encoding.UTF8.GetBytes("""{"title": "no id"}""")));
        Assert.AreEqual(SCErrorKind.BadResponse, error.Kind);
    }
}
