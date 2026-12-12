using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundCloudDownloader;

// JSON shapes returned by api-v2.soundcloud.com, the anonymous API that soundcloud.com's own web
// player uses. Everything is optional because SoundCloud omits fields freely (playlist entries
// beyond the first few are stubs that carry only an id).

sealed class SCUser
{
    public long? Id { get; init; }
    public string? Username { get; init; }
    public string? AvatarUrl { get; init; }
}

sealed class SCPublisherMetadata
{
    public string? Artist { get; init; }
}

sealed class SCTranscodingFormat
{
    [JsonPropertyName("protocol")]
    public string? StreamProtocol { get; init; }
    public string? MimeType { get; init; }
}

sealed class SCTranscoding
{
    public string? Url { get; init; }
    public string? Preset { get; init; }
    public bool? Snipped { get; init; }
    public string? Quality { get; init; }
    public SCTranscodingFormat? Format { get; init; }
}

sealed class SCMedia
{
    public List<SCTranscoding>? Transcodings { get; init; }
}

sealed class SCTrack
{
    [JsonRequired]
    public long Id { get; init; }
    public string? Title { get; init; }
    public string? PermalinkUrl { get; init; }
    public string? ArtworkUrl { get; init; }
    public long? Duration { get; init; }
    public string? Policy { get; init; }
    public SCUser? User { get; init; }
    public SCPublisherMetadata? PublisherMetadata { get; init; }
    public SCMedia? Media { get; init; }
    /// <summary>The track's "Buy" / "Free download" link (Bandcamp, Beatport, Hypeddit, …), if the uploader set one.</summary>
    public string? PurchaseUrl { get; init; }
    public string? PurchaseTitle { get; init; }

    [JsonIgnore]
    public string DisplayTitle => Strings.NonEmpty(Title) ?? $"Track {Id}";

    [JsonIgnore]
    public string DisplayArtist => Strings.NonEmpty(PublisherMetadata?.Artist) ?? Strings.NonEmpty(User?.Username) ?? "Unknown Artist";

    /// <summary>Only http(s) links; the value comes from the uploader.</summary>
    [JsonIgnore]
    public Uri? PurchasePageUrl =>
        Strings.NonEmpty(PurchaseUrl) is { } raw
            && Uri.TryCreate(raw, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            ? url
            : null;

    /// <summary>
    /// Artwork (or the uploader's avatar) at one of SoundCloud's fixed sizes, e.g. "t500x500".
    /// SoundCloud's URLs end in "-large.jpg" (100 px); the size is just a different suffix.
    /// </summary>
    public Uri? ArtworkUrlFor(string size)
    {
        var raw = Strings.NonEmpty(ArtworkUrl) ?? Strings.NonEmpty(User?.AvatarUrl);
        return raw != null && Uri.TryCreate(raw.Replace("-large.", $"-{size}."), UriKind.Absolute, out var url) ? url : null;
    }
}

sealed class SCPlaylist
{
    /// <summary>Numeric for user playlists and albums; SoundCloud's own "system" playlists use string ids.</summary>
    [JsonConverter(typeof(LenientInt64Converter))]
    public long? Id { get; init; }
    public string? Title { get; init; }
    public string? SecretToken { get; init; }
    public List<SCTrack>? Tracks { get; init; }
}

sealed class SCKind
{
    public string? Kind { get; init; }
}

sealed class SCStreamLocation
{
    public string? Url { get; init; }
}

/// <summary>Reads a number as a long and anything else (such as a string id) as null.</summary>
sealed class LenientInt64Converter : JsonConverter<long?>
{
    public override long? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var value))
        {
            return value;
        }
        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, long? value, JsonSerializerOptions options)
    {
        if (value is { } number)
        {
            writer.WriteNumberValue(number);
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

static class SCJson
{
    static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static T Decode<T>(byte[] data)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(data, Options) ?? throw new JsonException("null");
        }
        catch (JsonException)
        {
            throw SCException.BadResponse("SoundCloud sent a reply this app doesn't understand.");
        }
    }
}

enum SCErrorKind
{
    Http,
    ClientIdNotFound,
    BadResponse,
    NoStream,
    UnsupportedLink,
}

/// <summary>Errors talking to SoundCloud, with messages phrased for the person using the app.</summary>
sealed class SCException : Exception
{
    SCException(SCErrorKind kind, int status, string message) : base(message)
    {
        Kind = kind;
        Status = status;
    }

    public SCErrorKind Kind { get; }
    public int Status { get; }

    public static SCException Http(int status) => new(SCErrorKind.Http, status, status switch
    {
        401 or 403 => "SoundCloud refused access — the track may be private or blocked in your country.",
        404 => "Not found — the link may be wrong, or the track was deleted or made private.",
        429 => "SoundCloud is limiting requests. Wait a few minutes, then click Retry Failed.",
        _ => $"SoundCloud returned an error (HTTP {status}).",
    });

    public static SCException ClientIdNotFound() =>
        new(SCErrorKind.ClientIdNotFound, 0, "Couldn't connect to SoundCloud. Check your internet connection and try again.");

    public static SCException BadResponse(string message) => new(SCErrorKind.BadResponse, 0, message);
    public static SCException NoStream(string message) => new(SCErrorKind.NoStream, 0, message);
    public static SCException UnsupportedLink(string message) => new(SCErrorKind.UnsupportedLink, 0, message);
}
