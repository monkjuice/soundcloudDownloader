using System.Text.RegularExpressions;

namespace SoundCloudDownloader;

sealed class HlsMediaPlaylist
{
    /// <summary>fMP4 streams (SoundCloud's AAC) start with an initialization segment (EXT-X-MAP).</summary>
    public Uri? InitSegment { get; set; }
    public List<Uri> Segments { get; } = new();
    public bool IsEncrypted { get; set; }
}

/// <summary>
/// Just enough of HLS (RFC 8216) for SoundCloud's audio streams: VOD media playlists, plus picking
/// the highest-bandwidth variant if a master playlist shows up.
/// </summary>
static class HlsParser
{
    public static bool IsMasterPlaylist(string text) => text.Contains("#EXT-X-STREAM-INF");

    public static Uri? BestVariant(string text, Uri baseUrl)
    {
        (int Bandwidth, Uri Url)? best = null;
        int? pendingBandwidth = null;
        foreach (var line in Lines(text))
        {
            if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal))
            {
                pendingBandwidth = int.TryParse(Attribute("BANDWIDTH", line), out var bandwidth) ? bandwidth : 0;
            }
            else if (!line.StartsWith('#') && pendingBandwidth is { } bandwidth)
            {
                pendingBandwidth = null;
                if (Uri.TryCreate(baseUrl, line, out var url) && bandwidth > (best?.Bandwidth ?? -1))
                {
                    best = (bandwidth, url);
                }
            }
        }
        return best?.Url;
    }

    public static HlsMediaPlaylist ParseMedia(string text, Uri baseUrl)
    {
        var playlist = new HlsMediaPlaylist();
        foreach (var line in Lines(text))
        {
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                if (Attribute("URI", line) is { } uri && Uri.TryCreate(baseUrl, uri, out var url))
                {
                    playlist.InitSegment = url;
                }
            }
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
            {
                var method = Attribute("METHOD", line) ?? "NONE";
                if (!method.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                {
                    playlist.IsEncrypted = true;
                }
            }
            else if (!line.StartsWith('#'))
            {
                if (Uri.TryCreate(baseUrl, line, out var url))
                {
                    playlist.Segments.Add(url);
                }
            }
        }
        return playlist;
    }

    /// <summary>Value of an attribute in a tag line such as <c>#EXT-X-MAP:URI="init.mp4",BYTERANGE="..."</c>.</summary>
    public static string? Attribute(string name, string line) =>
        TextMatch.FirstCapture("(?:^|[:,])" + Regex.Escape(name) + "=(\"[^\"]*\"|[^,]*)", line)?.Trim('"');

    static IEnumerable<string> Lines(string text) =>
        text.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0);
}

static class HlsDownloader
{
    /// <summary>
    /// Downloads every segment of the stream, in order, into one file. Concatenation is all it
    /// takes: MP3 segments are plain MPEG frames, and init segment + fMP4 fragments form a valid
    /// fragmented MP4.
    /// </summary>
    public static async Task<HlsMediaPlaylist> DownloadAsync(Uri playlistUrl, string destination, Action<double> progress, CancellationToken cancellation)
    {
        var text = await Net.TextAsync(playlistUrl, cancellation).ConfigureAwait(false);
        var baseUrl = playlistUrl;
        if (HlsParser.IsMasterPlaylist(text))
        {
            var variant = HlsParser.BestVariant(text, playlistUrl) ?? throw SCException.BadResponse("The stream playlist is empty.");
            text = await Net.TextAsync(variant, cancellation).ConfigureAwait(false);
            baseUrl = variant;
        }

        var playlist = HlsParser.ParseMedia(text, baseUrl);
        if (playlist.IsEncrypted)
        {
            throw SCException.NoStream("This stream is encrypted and can't be saved.");
        }
        if (playlist.Segments.Count == 0)
        {
            throw SCException.BadResponse("The stream has no audio segments.");
        }

        await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        if (playlist.InitSegment is { } initSegment)
        {
            await file.WriteAsync(await Net.DataWithRetryAsync(initSegment, cancellation).ConfigureAwait(false), cancellation).ConfigureAwait(false);
        }
        for (var index = 0; index < playlist.Segments.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var data = await Net.DataWithRetryAsync(playlist.Segments[index], cancellation).ConfigureAwait(false);
            await file.WriteAsync(data, cancellation).ConfigureAwait(false);
            progress((index + 1) / (double)playlist.Segments.Count);
        }
        return playlist;
    }
}
