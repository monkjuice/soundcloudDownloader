using System.Text.RegularExpressions;

namespace SoundCloudDownloader;

/// <summary>
/// A SoundCloud link found in the pasted text. <see cref="Url"/> is null when the link points somewhere
/// this app can't handle (embeds, the API host, …), so the UI can say so instead of silently dropping it.
/// </summary>
sealed record FoundLink(string Text, Uri? Url);

static class LinkParser
{
    const string LinkPattern = @"(?<![a-z0-9.-])(?:https?://)?(?:[a-z0-9-]+\.)*soundcloud\.com/[^\s<>""'()\[\]{}|\\^`,]+";

    /// <summary>
    /// Finds every SoundCloud link in free text (one per line, comma separated, or mixed with other
    /// text), normalized and without duplicates, in the order they appear.
    /// </summary>
    public static List<FoundLink> Links(string text)
    {
        var seen = new HashSet<string>();
        var result = new List<FoundLink>();
        foreach (var raw in TextMatch.Matches(LinkPattern, text, RegexOptions.IgnoreCase))
        {
            var url = Normalize(raw);
            if (seen.Add(url?.AbsoluteUri ?? raw))
            {
                result.Add(new FoundLink(raw, url));
            }
        }
        return result;
    }

    /// <summary>
    /// Rewrites a link into the form SoundCloud's resolve endpoint accepts: https, bare
    /// "soundcloud.com" host, no query or fragment, no trailing slash. The resolver answers 404 for
    /// "www." / "m." hosts, tracking parameters and trailing slashes. Private links keep their
    /// secret token because it is a path component ("/artist/track/s-AbCdE").
    /// </summary>
    public static Uri? Normalize(string raw)
    {
        var text = raw.Trim().TrimEnd('.', ';', ':', '!', '?');
        if (!text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url))
        {
            return null;
        }
        string host;
        switch (url.Host.ToLowerInvariant())
        {
            case "soundcloud.com":
            case "www.soundcloud.com":
            case "m.soundcloud.com":
                host = "soundcloud.com";
                break;
            case "on.soundcloud.com":
                host = "on.soundcloud.com"; // share short link, expanded with a request before resolving
                break;
            default:
                return null;
        }
        var path = url.AbsolutePath;
        while (path.Length > 1 && path.EndsWith('/'))
        {
            path = path[..^1];
        }
        return path.Length > 1 ? new Uri($"https://{host}{path}") : null;
    }

    public static bool IsShortLink(Uri url) => url.Host == "on.soundcloud.com";
}
