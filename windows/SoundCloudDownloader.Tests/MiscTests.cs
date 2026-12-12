namespace SoundCloudDownloader.Tests;

[TestClass]
public sealed class FileNamingTests
{
    [TestMethod]
    public void NamesFilesArtistDashTitle()
    {
        Assert.AreEqual("Levi Ryan - crackshot w-gl0wrm", FileNaming.BaseName("Levi Ryan", "crackshot w/gl0wrm"));
    }

    [TestMethod]
    public void DoesNotRepeatAnArtistTheTitleAlreadyNames()
    {
        Assert.AreEqual("Artist - Song", FileNaming.BaseName("Label", "Artist - Song"));
        Assert.AreEqual("Forss Flickermood", FileNaming.BaseName("Forss", "Forss Flickermood"));
        Assert.AreEqual("Lev - Levitating", FileNaming.BaseName("Lev", "Levitating"));
    }

    [TestMethod]
    public void SanitizesUnsafeCharacters()
    {
        Assert.AreEqual("hidden- a-b c", FileNaming.Sanitize("  ..hidden: a/b\u0007\n  c.  "));
        Assert.AreEqual("Untitled", FileNaming.Sanitize("..."));
        var longName = FileNaming.Sanitize(new string('ü', 300));
        Assert.IsTrue(longName.Length <= 120);
        Assert.IsTrue(longName.Length > 0);
    }

    [TestMethod]
    public void RemovesWhatWindowsForbidsInNames()
    {
        Assert.AreEqual("What Edit Remix 'Live' - A-B", FileNaming.Sanitize("What? <Edit> *Remix* \"Live\" | A\\B"));
        // Windows would silently drop trailing dots, so "Track..." could never be found again.
        Assert.AreEqual("Track", FileNaming.Sanitize("Track..."));
    }

    [TestMethod]
    public void AvoidsWindowsDeviceNames()
    {
        Assert.AreEqual("_con", FileNaming.Sanitize("con"));
        Assert.AreEqual("_COM1.mix", FileNaming.Sanitize("COM1.mix"));
        Assert.AreEqual("Console", FileNaming.Sanitize("Console"));
        Assert.AreEqual("COM10", FileNaming.Sanitize("COM10"));
    }

    [TestMethod]
    public void DoesNotCutAnEmojiInHalf()
    {
        var name = FileNaming.Sanitize(new string('a', 119) + "😀b");
        Assert.AreEqual(new string('a', 119), name);
    }

    [TestMethod]
    public void FindsExistingDownloadsAndPicksFreeNames()
    {
        using var folder = new TemporaryFolder();
        var first = folder.File("Artist - Song.m4a");
        var streamed = OutputFormat.Original.ExistingFileExtensions();
        Assert.IsNull(FileNaming.ExistingAudioFile("Artist - Song", streamed, folder.Path));
        Assert.AreEqual(first, FileNaming.AvailablePath(first));

        File.WriteAllBytes(first, Array.Empty<byte>());
        Assert.AreEqual(first, FileNaming.ExistingAudioFile("Artist - Song", streamed, folder.Path));
        // Switching to AIFF fetches tracks again that were only saved as .m4a before.
        Assert.IsNull(FileNaming.ExistingAudioFile("Artist - Song", OutputFormat.Aiff.ExistingFileExtensions(), folder.Path));
        // Opus-only tracks can't become AIFF, so their .opus file counts as done in AIFF mode too.
        var opus = folder.File("Other - Track.opus");
        File.WriteAllBytes(opus, Array.Empty<byte>());
        Assert.AreEqual(opus, FileNaming.ExistingAudioFile("Other - Track", OutputFormat.Aiff.ExistingFileExtensions(), folder.Path));
        Assert.AreEqual("Artist - Song (2).m4a", Path.GetFileName(FileNaming.AvailablePath(first)));

        File.WriteAllBytes(folder.File("Artist - Song (2).m4a"), Array.Empty<byte>());
        Assert.AreEqual("Artist - Song (3).m4a", Path.GetFileName(FileNaming.AvailablePath(first)));
    }
}

[TestClass]
public sealed class ClientIdScraperTests
{
    [TestMethod]
    public void OnlyFollowsSoundCloudsOwnScripts()
    {
        var html = """
            <script src="https://dwt.soundcloud.com/tags.js"></script>
            <script crossorigin src="https://a-v2.sndcdn.com/assets/0-3810ccab.js"></script>
            <script src="https://cdn.cookielaw.org/consent/otSDKStub.js"></script>
            <script crossorigin src="https://a-v2.sndcdn.com/assets/55-42741096.js"></script>
            """;
        CollectionAssert.AreEqual(
            new[] { "0-3810ccab.js", "55-42741096.js" },
            ClientIdScraper.ScriptUrls(html).Select(url => Path.GetFileName(url.AbsolutePath)).ToArray());
    }

    [TestMethod]
    public void FindsTheClientIdInEitherForm()
    {
        Assert.AreEqual("abcdefghijklmnopqrstuvwxyz012345", ClientIdScraper.ClientId("""...,client_id:"abcdefghijklmnopqrstuvwxyz012345",env:"production"..."""));
        Assert.AreEqual("ABCDEFGHIJKLMNOPQRSTUVWXYZ012345", ClientIdScraper.ClientId("fetch('/x?client_id=ABCDEFGHIJKLMNOPQRSTUVWXYZ012345&app=1')"));
        Assert.IsNull(ClientIdScraper.ClientId("""client_id:"tooShort" """));
    }

    [TestMethod]
    public void CachesOnlyWellFormedClientIds()
    {
        using var folder = new TemporaryFolder();
        var store = new ClientIdStore(Path.Combine(folder.Path, "cache", "client-id.txt"));
        Assert.IsNull(store.Load());
        store.Save("abcdefghijklmnopqrstuvwxyz012345");
        Assert.AreEqual("abcdefghijklmnopqrstuvwxyz012345", store.Load());
        File.WriteAllText(Path.Combine(folder.Path, "cache", "client-id.txt"), "not an id");
        Assert.IsNull(store.Load());
    }
}

[TestClass]
public sealed class NetTests
{
    [TestMethod]
    public void AppendsToAnExistingQuery()
    {
        var url = new Uri("https://api-v2.soundcloud.com/media/soundcloud:tracks:1/x/stream/hls?secret_token=s-8Pjrp");
        Assert.AreEqual(
            "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/x/stream/hls?secret_token=s-8Pjrp&client_id=abc",
            Net.AppendingQuery(new[] { ("client_id", "abc") }, url).AbsoluteUri);
    }

    [TestMethod]
    public void EncodesValuesStrictly()
    {
        var url = Net.AppendingQuery(new[] { ("url", "https://soundcloud.com/a/b?x=1&y=2+3") }, new Uri("https://api-v2.soundcloud.com/resolve"));
        Assert.AreEqual("https://api-v2.soundcloud.com/resolve?url=https%3A%2F%2Fsoundcloud.com%2Fa%2Fb%3Fx%3D1%26y%3D2%2B3", url.AbsoluteUri);
        Assert.AreEqual("%C3%BC%20%21%2A%27%28%29", Net.StrictlyEncoded("ü !*'()"));
    }

    [TestMethod]
    public void RetriesTimeoutsAndServerErrorsButNotStop()
    {
        Assert.IsTrue(Net.IsTransient(new TimeoutException()));
        Assert.IsTrue(Net.IsTransient(new HttpRequestException()));
        Assert.IsTrue(Net.IsTransient(SCException.Http(503)));
        Assert.IsFalse(Net.IsTransient(SCException.Http(404)));
        Assert.IsFalse(Net.IsTransient(new OperationCanceledException()));
        Assert.IsTrue(Net.IsCancellation(new TaskCanceledException()));
        Assert.IsFalse(Net.IsCancellation(new TimeoutException()));
    }
}

[TestClass]
public sealed class DownloadQueueTests
{
    [TestMethod]
    public void ReportsWhenNoLinksWereFound()
    {
        var queue = new DownloadQueue();
        Assert.IsFalse(queue.Add("nothing to see here", Path.GetTempPath(), true, OutputFormat.Aiff));
        Assert.AreEqual(0, queue.Items.Count);
    }

    [TestMethod]
    public void ShowsUnsupportedSoundCloudLinksAsFailed()
    {
        var queue = new DownloadQueue();
        Assert.IsTrue(queue.Add("https://w.soundcloud.com/player/?url=x", Path.GetTempPath(), true, OutputFormat.Aiff));
        Assert.AreEqual(1, queue.Items.Count);
        Assert.AreEqual(1, queue.FailedCount);
        Assert.IsFalse(queue.HasRetryable);
    }

    [TestMethod]
    public void DescribesEachStateOnTheRowsSecondLine()
    {
        var item = new TrackItem("Song", "Artist", TrackStatus.Downloading) { FormatLabel = "AAC 160 kbps", Fraction = 0.426 };
        Assert.AreEqual("Artist · AAC 160 kbps · 42%", TrackListView.DetailText(item));
        item.Status = TrackStatus.Skipped;
        Assert.AreEqual("Artist · Already in the folder", TrackListView.DetailText(item));
        item.Fail("Not found");
        Assert.AreEqual("Not found", TrackListView.DetailText(item));
    }
}
