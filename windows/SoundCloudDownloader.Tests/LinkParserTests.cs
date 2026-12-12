namespace SoundCloudDownloader.Tests;

[TestClass]
public sealed class LinkParserTests
{
    [TestMethod]
    public void FindsLinksInMixedTextNormalizesAndDeduplicates()
    {
        var text = """
            Check these out:
            https://www.soundcloud.com/forss/flickermood/?si=abc123&utm_source=clipboard
            m.soundcloud.com/leviryan/sets/out-of-spite#t=0:30
            (https://soundcloud.com/forss/flickermood).
            """;
        var links = LinkParser.Links(text);
        CollectionAssert.AreEqual(
            new[] { "https://soundcloud.com/forss/flickermood", "https://soundcloud.com/leviryan/sets/out-of-spite" },
            links.Select(link => link.Url?.AbsoluteUri).ToArray());
    }

    [TestMethod]
    public void AcceptsCommaSeparatedLinks()
    {
        var links = LinkParser.Links("soundcloud.com/a/one,soundcloud.com/b/two");
        CollectionAssert.AreEqual(
            new[] { "https://soundcloud.com/a/one", "https://soundcloud.com/b/two" },
            links.Select(link => link.Url?.AbsoluteUri).ToArray());
    }

    [TestMethod]
    public void KeepsTheSecretTokenOfPrivateLinks()
    {
        var url = LinkParser.Normalize("https://soundcloud.com/jaimemf/youtube-dl-test-video-a-y-baw/s-8Pjrp?si=x");
        Assert.AreEqual("https://soundcloud.com/jaimemf/youtube-dl-test-video-a-y-baw/s-8Pjrp", url?.AbsoluteUri);
    }

    [TestMethod]
    public void ReportsSoundCloudLinksItCannotHandle()
    {
        var links = LinkParser.Links("https://w.soundcloud.com/player/?url=https%3A%2F%2Fapi.soundcloud.com%2Ftracks%2F293");
        Assert.AreEqual(1, links.Count);
        Assert.IsNull(links[0].Url);
    }

    [TestMethod]
    public void IgnoresOtherSites()
    {
        Assert.AreEqual(0, LinkParser.Links("https://youtube.com/watch?v=1 and notsoundcloud.com/a/b").Count);
    }

    [TestMethod]
    public void RejectsTheBareHomePage()
    {
        Assert.IsNull(LinkParser.Normalize("https://soundcloud.com/"));
    }

    [TestMethod]
    public void RecognizesShareShortLinks()
    {
        var url = LinkParser.Normalize("https://on.soundcloud.com/AbCd1234");
        Assert.IsNotNull(url);
        Assert.IsTrue(LinkParser.IsShortLink(url));
        Assert.IsFalse(LinkParser.IsShortLink(LinkParser.Normalize("soundcloud.com/forss/flickermood")!));
    }
}
