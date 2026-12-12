namespace SoundCloudDownloader;

enum AudioCodec
{
    Aac,
    Mp3,
    Opus,
}

static class AudioCodecInfo
{
    public static string DisplayName(this AudioCodec codec) => codec switch
    {
        AudioCodec.Aac => "AAC",
        AudioCodec.Mp3 => "MP3",
        _ => "Opus",
    };

    public static string FileExtension(this AudioCodec codec) => codec switch
    {
        AudioCodec.Aac => "m4a",
        AudioCodec.Mp3 => "mp3",
        _ => "opus",
    };

    /// <summary>
    /// Rough perceptual quality per kbps, relative to MP3. Opus is ranked by quality here but still
    /// loses to AAC/MP3 at the bitrates SoundCloud serves (64 kbps), which also suits DJ software:
    /// rekordbox doesn't read .opus files.
    /// </summary>
    public static int QualityWeight(this AudioCodec codec) => codec switch
    {
        AudioCodec.Aac => 125,
        AudioCodec.Mp3 => 100,
        _ => 150,
    };
}

/// <summary>One stream SoundCloud offers for a track ("transcoding" in its API).</summary>
/// <param name="ApiUrl">API address that, given a client_id, answers with the actual (signed, short-lived) stream URL.</param>
sealed record StreamCandidate(Uri ApiUrl, AudioCodec Codec, int Kbps, bool IsHls)
{
    public string Label => $"{Codec.DisplayName()} {Kbps} kbps";
}

/// <summary>
/// Picks the best stream: highest quality first, a single-file (progressive) download before HLS
/// when the quality is equal. Skips 30-second previews, DRM-encrypted streams and the "abr" adaptive
/// playlists (yt-dlp treats those as broken too).
/// </summary>
static class StreamSelector
{
    public static List<StreamCandidate> Candidates(SCTrack track) =>
        (track.Media?.Transcodings ?? new List<SCTranscoding>())
            .Select(Candidate)
            .OfType<StreamCandidate>()
            .OrderByDescending(Score)
            .ToList();

    public static StreamCandidate? Candidate(SCTranscoding transcoding)
    {
        if (transcoding.Url is not { } urlString || !Uri.TryCreate(urlString, UriKind.Absolute, out var url) || transcoding.Preset is not { } preset)
        {
            return null;
        }
        if (preset.StartsWith("abr", StringComparison.OrdinalIgnoreCase)) return null;
        if (transcoding.Snipped == true || urlString.Contains("/preview/")) return null;
        var streamProtocol = transcoding.Format?.StreamProtocol ?? "progressive";
        if (IsEncrypted(streamProtocol, urlString)) return null;
        if (Codec(transcoding.Format?.MimeType, preset) is not { } codec) return null;
        var isHls = streamProtocol == "hls" || urlString.Contains("/hls");
        return new StreamCandidate(url, codec, Kbps(preset, codec, transcoding.Quality), isHls);
    }

    /// <summary>Why a track has no usable stream, phrased for the person using the app.</summary>
    public static string UnavailableReason(SCTrack track)
    {
        if (track.Policy == "BLOCK")
        {
            return "This track isn't available in your country.";
        }
        var transcodings = track.Media?.Transcodings ?? new List<SCTranscoding>();
        if (transcodings.Count == 0)
        {
            return "SoundCloud offers no stream for this track.";
        }
        if (transcodings.Any(t => t.Snipped == true))
        {
            return "Only a 30-second preview is available (SoundCloud Go+ track).";
        }
        if (transcodings.Any(t => IsEncrypted(t.Format?.StreamProtocol ?? "", t.Url ?? "")))
        {
            return "This track is DRM-protected and can't be saved.";
        }
        return "No downloadable stream found for this track.";
    }

    public static bool IsEncrypted(string streamProtocol, string url) =>
        streamProtocol.StartsWith("ctr-", StringComparison.Ordinal)
        || streamProtocol.StartsWith("cbc-", StringComparison.Ordinal)
        || streamProtocol == "encrypted-hls"
        || url.Contains("/encrypted-hls");

    public static AudioCodec? Codec(string? mimeType, string preset)
    {
        var mime = (mimeType ?? "").ToLowerInvariant();
        if (mime.Contains("mp4a") || mime.Contains("audio/mp4") || mime.Contains("aac")) return AudioCodec.Aac;
        if (mime.Contains("opus") || mime.Contains("ogg")) return AudioCodec.Opus;
        if (mime.Contains("audio/mpeg") && !mime.Contains("mpegurl")) return AudioCodec.Mp3;
        var name = preset.ToLowerInvariant();
        if (name.StartsWith("aac", StringComparison.Ordinal)) return AudioCodec.Aac;
        if (name.StartsWith("mp3", StringComparison.Ordinal)) return AudioCodec.Mp3;
        if (name.StartsWith("opus", StringComparison.Ordinal)) return AudioCodec.Opus;
        return null;
    }

    /// <summary>
    /// Presets such as "aac_160k" carry their bitrate; older ones ("mp3_0_0", "opus_0_0") have
    /// fixed, well-known bitrates.
    /// </summary>
    public static int Kbps(string preset, AudioCodec codec, string? quality)
    {
        if (TextMatch.FirstCapture(@"(\d+)k$", preset) is { } digits && int.TryParse(digits, out var value))
        {
            return value;
        }
        return codec switch
        {
            AudioCodec.Aac => quality == "hq" ? 256 : 128,
            AudioCodec.Mp3 => 128,
            _ => 64,
        };
    }

    public static int Score(StreamCandidate candidate) =>
        candidate.Kbps * candidate.Codec.QualityWeight() * 10 + (candidate.IsHls ? 0 : 1);
}
