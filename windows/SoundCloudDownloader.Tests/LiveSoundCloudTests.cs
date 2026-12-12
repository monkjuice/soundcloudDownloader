namespace SoundCloudDownloader.Tests;

/// <summary>
/// End-to-end checks against the real soundcloud.com. They need the network and depend on
/// SoundCloud, so they only run when SC_LIVE_TESTS=1 (CI runs them in a separate, non-blocking step).
/// </summary>
[TestClass]
[TestCategory("Live")]
public sealed class LiveSoundCloudTests
{
    static readonly IProgress<DownloadProgress> NoProgress = new Progress<DownloadProgress>(_ => { });

    [TestInitialize]
    public void RequireOptIn()
    {
        if (Environment.GetEnvironmentVariable("SC_LIVE_TESTS") != "1")
        {
            Assert.Inconclusive("Set SC_LIVE_TESTS=1 to run against soundcloud.com");
        }
    }

    [TestMethod]
    public Task DownloadsAnAacTrackEndToEnd() => DownloadFlickermood(OutputFormat.Original, "m4a", 1_000_000);

    // 16-bit stereo 44.1 kHz is about 10 MB per minute.
    [TestMethod]
    public Task DownloadsAnAacTrackAsAiff() => DownloadFlickermood(OutputFormat.Aiff, "aiff", 30_000_000);

    static async Task DownloadFlickermood(OutputFormat format, string expectedExtension, long minimumSize)
    {
        var client = new SoundCloudClient();
        var resolved = await client.ResolveAsync(new Uri("https://soundcloud.com/forss/flickermood"), CancellationToken.None);
        if (resolved is not ResolvedLink.Track(var track))
        {
            Assert.Fail($"Expected a track, got {resolved}");
            return;
        }
        using var folder = new TemporaryFolder();
        var outcome = await new TrackDownloader(client).DownloadAsync(track, folder.Path, null, format, NoProgress, CancellationToken.None);
        if (outcome is not DownloadOutcome.Saved(var file, var label))
        {
            Assert.Fail($"Expected a new file, got {outcome}");
            return;
        }
        double seconds;
        string? title;
        if (expectedExtension == "aiff")
        {
            var aiff = AiffFile.Read(file);
            seconds = aiff.Seconds;
            title = aiff.Id3Tag == null ? null : Id3Tag.Text(aiff.Id3Tag, "TIT2");
        }
        else
        {
            seconds = (await AudioProbe.DecodeAsync(file)).Seconds;
            title = ShellProperties.Title(file);
        }
        var size = new FileInfo(file).Length;
        Console.WriteLine($"LIVE: {Path.GetFileName(file)} | {label} | {size} bytes | {seconds:0.0} s | title: {title ?? "-"}");

        Assert.AreEqual(expectedExtension, Path.GetExtension(file).TrimStart('.'));
        Assert.AreEqual("Flickermood", title);
        Assert.AreEqual((track.Duration ?? 0) / 1000.0, seconds, 2);
        Assert.IsTrue(size > minimumSize, $"{size} bytes");
    }

    [TestMethod]
    public async Task DownloadsAPrivateMp3TrackEndToEnd()
    {
        var client = new SoundCloudClient();
        var resolved = await client.ResolveAsync(new Uri("https://soundcloud.com/jaimemf/youtube-dl-test-video-a-y-baw/s-8Pjrp"), CancellationToken.None);
        if (resolved is not ResolvedLink.Track(var track))
        {
            Assert.Fail($"Expected a track, got {resolved}");
            return;
        }
        using var folder = new TemporaryFolder();
        var outcome = await new TrackDownloader(client).DownloadAsync(track, folder.Path, null, OutputFormat.Original, NoProgress, CancellationToken.None);
        if (outcome is not DownloadOutcome.Saved(var file, var label))
        {
            Assert.Fail($"Expected a new file, got {outcome}");
            return;
        }
        var seconds = (await AudioProbe.DecodeAsync(file)).Seconds;
        Console.WriteLine($"LIVE: {Path.GetFileName(file)} | {label} | {seconds:0.0} s");

        Assert.AreEqual(".mp3", Path.GetExtension(file));
        Assert.AreEqual(9.9, seconds, 1);
    }

    [TestMethod]
    public async Task LoadsEveryTrackOfAPlaylist()
    {
        var client = new SoundCloudClient();
        var resolved = await client.ResolveAsync(new Uri("https://soundcloud.com/leviryan/sets/out-of-spite"), CancellationToken.None);
        if (resolved is not ResolvedLink.Playlist(var playlist))
        {
            Assert.Fail($"Expected a playlist, got {resolved}");
            return;
        }
        var entries = await client.TracksAsync(playlist, CancellationToken.None);
        var playable = entries.Count(entry => entry.Track != null && StreamSelector.Candidates(entry.Track).Count > 0);
        Console.WriteLine($"LIVE: playlist '{playlist.Title}' has {entries.Count} tracks, {playable} downloadable");

        Assert.AreEqual(playlist.Tracks?.Count, entries.Count);
        Assert.IsTrue(entries.Count > 5, "more than the 5 SoundCloud embeds in full");
        Assert.AreEqual(entries.Count, playable);
    }
}
