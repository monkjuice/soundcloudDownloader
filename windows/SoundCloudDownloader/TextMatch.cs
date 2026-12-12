using System.Text.RegularExpressions;

namespace SoundCloudDownloader;

/// <summary>Small regular-expression helpers, the counterpart of the Mac app's TextMatch.</summary>
static class TextMatch
{
    // The texts searched come from the clipboard and from soundcloud.com, so bound the time a
    // pathological input can take.
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>The first capture group of the first match, if any.</summary>
    public static string? FirstCapture(string pattern, string text, RegexOptions options = RegexOptions.None) =>
        Captures(pattern, text, options).FirstOrDefault();

    /// <summary>The first capture group of every match.</summary>
    public static List<string> Captures(string pattern, string text, RegexOptions options = RegexOptions.None)
    {
        var result = new List<string>();
        foreach (Match match in new Regex(pattern, options | RegexOptions.CultureInvariant, Timeout).Matches(text))
        {
            if (match.Groups.Count > 1 && match.Groups[1].Success)
            {
                result.Add(match.Groups[1].Value);
            }
        }
        return result;
    }

    /// <summary>The whole text of every match.</summary>
    public static List<string> Matches(string pattern, string text, RegexOptions options = RegexOptions.None) =>
        new Regex(pattern, options | RegexOptions.CultureInvariant, Timeout).Matches(text).Select(match => match.Value).ToList();
}

static class Strings
{
    /// <summary>The trimmed value, or null when it is null or only whitespace.</summary>
    public static string? NonEmpty(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
