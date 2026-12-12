namespace SoundCloudDownloader;

abstract record ResolvedLink
{
    public sealed record Track(SCTrack Value) : ResolvedLink;
    public sealed record Playlist(SCPlaylist Value) : ResolvedLink;
    public sealed record Unsupported(string Kind) : ResolvedLink;
}

/// <param name="Track">null when SoundCloud no longer returns the track (deleted, private or blocked).</param>
sealed record PlaylistEntry(long Id, SCTrack? Track);

/// <summary>
/// Talks to api-v2.soundcloud.com the way soundcloud.com's own web player does: with the public
/// "client_id" embedded in the site's JavaScript, and the person's sign-in when they gave one
/// (<see cref="SoundCloudAccount"/>). No registered API key. Safe to use from several downloads at once.
/// </summary>
sealed class SoundCloudClient
{
    public static readonly Uri ApiBase = new("https://api-v2.soundcloud.com/");

    readonly ClientIdStore store;
    readonly SoundCloudAccount? account;
    readonly object gate = new();
    string? clientId;
    Task<string>? clientIdTask;

    /// <param name="account">The sign-in to send with API requests; null for anonymous requests only.</param>
    public SoundCloudClient(ClientIdStore? store = null, SoundCloudAccount? account = null)
    {
        this.store = store ?? ClientIdStore.Default;
        this.account = account;
        clientId = this.store.Load();
    }

    /// <summary>Signs <see cref="SoundCloudAccount"/> in with pasted cookie values; see <see cref="SoundCloudAccount.SignInAsync"/>.</summary>
    public async Task<string?> SignInAsync(string refreshText, string accessText, CancellationToken cancellation)
    {
        if (account == null)
        {
            throw new InvalidOperationException("This client has no account to sign in.");
        }
        var id = await CurrentClientIdAsync(cancellation).ConfigureAwait(false);
        return await account.SignInAsync(refreshText, accessText, id, cancellation).ConfigureAwait(false);
    }

    /// <summary>The sign-in only ever goes to SoundCloud's API over HTTPS, never to media or other hosts.</summary>
    public static bool SendsSignInTo(Uri url) => url.Scheme == Uri.UriSchemeHttps && url.Host == ApiBase.Host;

    public async Task<ResolvedLink> ResolveAsync(Uri url, CancellationToken cancellation)
    {
        var data = await ApiDataAsync(new Uri(ApiBase, "resolve"), new[] { ("url", url.AbsoluteUri) }, cancellation).ConfigureAwait(false);
        var kind = SCJson.Decode<SCKind>(data).Kind ?? "";
        return kind switch
        {
            "track" => new ResolvedLink.Track(SCJson.Decode<SCTrack>(data)),
            "playlist" or "system-playlist" => new ResolvedLink.Playlist(SCJson.Decode<SCPlaylist>(data)),
            _ => new ResolvedLink.Unsupported(kind),
        };
    }

    /// <summary>
    /// The playlist's tracks in order. SoundCloud embeds full details for only the first few;
    /// the rest arrive as bare ids and are fetched here, 50 per request.
    /// </summary>
    public async Task<List<PlaylistEntry>> TracksAsync(SCPlaylist playlist, CancellationToken cancellation)
    {
        var listed = playlist.Tracks ?? new List<SCTrack>();
        var missingIds = listed.Where(track => track.Media == null).Select(track => track.Id).ToList();
        var fetched = new Dictionary<long, SCTrack>();
        foreach (var chunk in missingIds.Chunk(50))
        {
            var query = new List<(string, string)> { ("ids", string.Join(",", chunk)) };
            if (playlist.SecretToken is { } token && playlist.Id is { } playlistId)
            {
                query.Add(("playlistId", playlistId.ToString()));
                query.Add(("playlistSecretToken", token));
            }
            var data = await ApiDataAsync(new Uri(ApiBase, "tracks"), query, cancellation).ConfigureAwait(false);
            foreach (var track in SCJson.Decode<List<SCTrack>>(data))
            {
                fetched[track.Id] = track;
            }
        }
        return listed
            .Select(track => new PlaylistEntry(track.Id, track.Media != null ? track : fetched.GetValueOrDefault(track.Id)))
            .ToList();
    }

    /// <summary>Exchanges a stream's API address for the real, signed media URL (valid for a short while).</summary>
    public async Task<Uri> StreamUrlAsync(StreamCandidate candidate, CancellationToken cancellation)
    {
        var data = await ApiDataAsync(candidate.ApiUrl, Array.Empty<(string, string)>(), cancellation).ConfigureAwait(false);
        var location = SCJson.Decode<SCStreamLocation>(data).Url;
        if (location == null || !Uri.TryCreate(location, UriKind.Absolute, out var url))
        {
            throw SCException.BadResponse("SoundCloud didn't return a stream address.");
        }
        return url;
    }

    /// <summary>on.soundcloud.com share links redirect to the real track or playlist page.</summary>
    public async Task<Uri> ExpandShortLinkAsync(Uri url, CancellationToken cancellation)
    {
        using var response = await Net.GetAsync(url, cancellation).ConfigureAwait(false);
        var finalUrl = response.RequestMessage?.RequestUri;
        if (finalUrl == null || LinkParser.Normalize(finalUrl.AbsoluteUri) is not { } expanded || LinkParser.IsShortLink(expanded))
        {
            throw SCException.UnsupportedLink("Couldn't open this short link. Paste the full soundcloud.com link instead.");
        }
        return expanded;
    }

    // API plumbing

    async Task<byte[]> ApiDataAsync(Uri url, IEnumerable<(string, string)> query, CancellationToken cancellation)
    {
        var id = await CurrentClientIdAsync(cancellation).ConfigureAwait(false);
        var token = account != null && SendsSignInTo(url) ? await account.AccessTokenAsync(id, cancellation).ConfigureAwait(false) : null;
        var refreshedClientId = false;
        var rejectedToken = false;
        var rateLimitWaits = 0;
        while (true)
        {
            var requestUrl = Net.AppendingQuery(new[] { ("client_id", id) }.Concat(query), url);
            using var response = await Net.GetAsync(requestUrl, cancellation, token == null ? null : "OAuth " + token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 200 and < 300)
            {
                return await Net.ReadBodyAsync(response, cancellation).ConfigureAwait(false);
            }
            // SoundCloud rotates the web client id now and then; a stale one gets 401/403.
            if ((status == 401 || status == 403) && !refreshedClientId)
            {
                refreshedClientId = true;
                id = await RefreshClientIdAsync(id, cancellation).ConfigureAwait(false);
                continue;
            }
            // Still refused with a fresh client id: the sign-in expired or was revoked. Renew it if possible,
            // otherwise carry on signed out (free streams) rather than failing the track.
            if (status == 401 && token != null && !rejectedToken)
            {
                rejectedToken = true;
                token = await account!.RejectedAsync(token, id, cancellation).ConfigureAwait(false);
                continue;
            }
            // The API allows roughly 600 requests per 10 minutes; back off and try again.
            if (status == 429 && rateLimitWaits < 3)
            {
                rateLimitWaits += 1;
                await Task.Delay(TimeSpan.FromSeconds(20 * rateLimitWaits), cancellation).ConfigureAwait(false);
                continue;
            }
            throw SCException.Http(status);
        }
    }

    Task<string> CurrentClientIdAsync(CancellationToken cancellation)
    {
        lock (gate)
        {
            if (clientId != null)
            {
                return Task.FromResult(clientId);
            }
        }
        return RefreshClientIdAsync(null, cancellation);
    }

    /// <summary>
    /// Fetches a fresh client id, unless another request already replaced the stale one.
    /// Concurrent callers share a single fetch.
    /// </summary>
    async Task<string> RefreshClientIdAsync(string? staleId, CancellationToken cancellation)
    {
        Task<string> fetch;
        lock (gate)
        {
            if (clientId != null && clientId != staleId)
            {
                return clientId;
            }
            if (clientIdTask == null || clientIdTask.IsCompleted)
            {
                // Not tied to one caller's Stop: other downloads may be waiting for the same id.
                clientIdTask = Task.Run(FetchAndStoreClientIdAsync);
            }
            fetch = clientIdTask;
        }
        return await fetch.WaitAsync(cancellation).ConfigureAwait(false);
    }

    async Task<string> FetchAndStoreClientIdAsync()
    {
        var id = await ClientIdScraper.FetchAsync(CancellationToken.None).ConfigureAwait(false);
        lock (gate)
        {
            clientId = id;
        }
        store.Save(id);
        return id;
    }
}

/// <summary>
/// Finds the public client id that soundcloud.com's web player sends with every API request. It
/// lives in one of the site's JavaScript bundles; the newest bundles are listed last.
/// </summary>
static class ClientIdScraper
{
    public static async Task<string> FetchAsync(CancellationToken cancellation)
    {
        var home = await Net.TextAsync(new Uri("https://soundcloud.com/"), cancellation).ConfigureAwait(false);
        foreach (var script in Enumerable.Reverse(ScriptUrls(home)))
        {
            string javascript;
            try
            {
                javascript = await Net.TextAsync(script, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (!Net.IsCancellation(error))
            {
                continue; // one unreachable bundle doesn't matter; the id is usually in the next one
            }
            if (ClientId(javascript) is { } id)
            {
                return id;
            }
        }
        throw SCException.ClientIdNotFound();
    }

    /// <summary>Script URLs on SoundCloud's own asset host (third-party scripts are skipped).</summary>
    public static List<Uri> ScriptUrls(string html) =>
        TextMatch.Captures("<script[^>]+src=\"([^\"]+)\"", html)
            .Select(raw => Uri.TryCreate(raw, UriKind.Absolute, out var url) ? url : null)
            .OfType<Uri>()
            .Where(url => url.Scheme == Uri.UriSchemeHttps && url.Host.EndsWith("sndcdn.com", StringComparison.Ordinal))
            .ToList();

    public static string? ClientId(string javascript) =>
        TextMatch.FirstCapture(@"client_id\s*:\s*""([0-9a-zA-Z]{32})""", javascript)
            ?? TextMatch.FirstCapture("client_id=([0-9a-zA-Z]{32})", javascript);
}
