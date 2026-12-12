using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SoundCloudDownloader;

enum AccountState
{
    SignedOut,
    SignedIn,
    /// <summary>The sign-in stopped working (expired or revoked); the app uses the free streams until the next sign-in.</summary>
    Expired,
}

/// <summary>A signed-in session: soundcloud.com's own web tokens. Either token may be missing.</summary>
sealed record AccountTokens(string? AccessToken, string? RefreshToken, string? Username);

/// <summary>A sign-in that SoundCloud refused, or that the person pasted wrongly; the message is for them.</summary>
sealed class SignInException : Exception
{
    public SignInException(string message) : base(message)
    {
    }
}

/// <summary>
/// The optional SoundCloud sign-in. Signed in, api-v2 also lists the HQ streams (AAC 256 kbps) the account's plan
/// includes, and <see cref="StreamSelector"/> picks them. The tokens are the soundcloud.com web player's own: an access
/// token (a JWT valid for 24 hours, sent as "Authorization: OAuth …" to api-v2 only) and, optionally, the refresh
/// token that renews it. Every renewal returns a new refresh token and retires the old one, so the app needs a session
/// of its own (signed in from a private browser window) rather than the browser's everyday one.
/// Safe to use from several downloads at once.
/// </summary>
sealed class SoundCloudAccount
{
    public static readonly Uri TokenEndpoint = new("https://secure.soundcloud.com/oauth/token");
    public static readonly SoundCloudAccount Shared = new(new AccountStore(Path.Combine(AppFolders.Data, "account.dat")));

    /// <summary>Renew this long before the access token expires, so a long playlist doesn't run into the expiry.</summary>
    static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(5);

    readonly AccountStore store;
    readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send;
    readonly Func<DateTimeOffset> clock;
    readonly SemaphoreSlim renewal = new(1, 1);
    readonly object gate = new();
    AccountTokens? tokens;
    string? expiredUsername;

    public SoundCloudAccount(
        AccountStore store,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? send = null,
        Func<DateTimeOffset>? clock = null)
    {
        this.store = store;
        this.send = send ?? ((request, cancellation) => Net.Client.SendAsync(request, cancellation));
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        tokens = store.Load();
    }

    /// <summary>Raised after every change of <see cref="State"/>, possibly on a background thread.</summary>
    public event EventHandler? Changed;

    public AccountState State
    {
        get
        {
            lock (gate)
            {
                return tokens != null ? AccountState.SignedIn : expiredUsername != null ? AccountState.Expired : AccountState.SignedOut;
            }
        }
    }

    public string? Username
    {
        get
        {
            lock (gate)
            {
                return tokens?.Username ?? expiredUsername;
            }
        }
    }

    /// <summary>When an access-only sign-in stops working; null when it renews itself or the expiry is unknown.</summary>
    public DateTimeOffset? EndsAt
    {
        get
        {
            lock (gate)
            {
                return tokens is { RefreshToken: null, AccessToken: { } access } ? Expiry(access) : null;
            }
        }
    }

    /// <summary>
    /// The access token to send with an API request, renewed first if it is about to expire. Null when signed out, or
    /// when the sign-in can't be renewed any more (then <see cref="State"/> becomes <see cref="AccountState.Expired"/>).
    /// </summary>
    public async Task<string?> AccessTokenAsync(string clientId, CancellationToken cancellation)
    {
        var current = Snapshot();
        if (current == null)
        {
            return null;
        }
        if (current.AccessToken != null && !ExpiresSoon(current.AccessToken))
        {
            return current.AccessToken;
        }
        return await RenewAsync(current.AccessToken, clientId, cancellation).ConfigureAwait(false);
    }

    /// <summary>The API refused <paramref name="rejected"/>: returns a renewed token, or null to carry on signed out.</summary>
    public Task<string?> RejectedAsync(string rejected, string clientId, CancellationToken cancellation) =>
        RenewAsync(rejected, clientId, cancellation);

    /// <summary>
    /// Signs in with pasted cookie values. A refresh token is renewed right away, which checks it and gives the app
    /// tokens of its own; an access token alone is checked with /me. Returns a warning if the sign-in couldn't be saved.
    /// </summary>
    public async Task<string?> SignInAsync(string refreshText, string accessText, string clientId, CancellationToken cancellation)
    {
        var refresh = PastedToken(refreshText, "oauth_refresh_token");
        var access = PastedToken(accessText, "oauth_token");
        if (refresh == null && access == null)
        {
            throw new SignInException("Paste the value of oauth_refresh_token or oauth_token from soundcloud.com's cookies.");
        }
        if (refresh == null)
        {
            // Only an access token: /me is the check.
            var username = await UsernameAsync(access!, clientId, cancellation).ConfigureAwait(false);
            return Replace(new AccountTokens(access, null, username));
        }
        TokenResponse renewed;
        try
        {
            renewed = await RequestRenewalAsync(refresh, ClientIdFor(access, clientId)).ConfigureAwait(false);
        }
        catch (SignInRejected)
        {
            throw new SignInException("SoundCloud didn't accept this refresh token. It works only once: sign in again in a private window and copy the new oauth_refresh_token.");
        }
        // The pasted refresh token is spent now, so keep the new tokens before anything else can fail.
        var tokensNow = new AccountTokens(renewed.AccessToken, renewed.RefreshToken ?? refresh, null);
        var warning = Replace(tokensNow);
        try
        {
            var username = await UsernameAsync(renewed.AccessToken, clientId, cancellation).ConfigureAwait(false);
            warning = Replace(tokensNow with { Username = username }) ?? warning;
        }
        catch (Exception error) when (error is SignInException or SCException or HttpRequestException or TimeoutException)
        {
            // Signed in all the same; only the name shown in the window is missing.
            Debug.WriteLine($"Couldn't look up the account name: {error.Message}");
        }
        return warning;
    }

    /// <summary>Makes <paramref name="next"/> the sign-in and saves it; returns a warning if saving failed.</summary>
    string? Replace(AccountTokens next)
    {
        lock (gate)
        {
            tokens = next;
            expiredUsername = null;
        }
        var saveError = store.Save(next);
        Changed?.Invoke(this, EventArgs.Empty);
        return saveError == null ? null : $"Signed in, but the sign-in couldn't be saved for next time: {saveError}";
    }

    public void SignOut()
    {
        lock (gate)
        {
            tokens = null;
            expiredUsername = null;
        }
        if (store.Save(null) is { } error)
        {
            Debug.WriteLine($"Couldn't delete the saved sign-in: {error}");
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    AccountTokens? Snapshot()
    {
        lock (gate)
        {
            return tokens;
        }
    }

    /// <summary>
    /// Replaces <paramref name="stale"/> (the access token the caller saw) with a renewed one. Concurrent callers share
    /// one renewal: whoever waited finds the token already replaced.
    /// </summary>
    async Task<string?> RenewAsync(string? stale, string clientId, CancellationToken cancellation)
    {
        await renewal.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var current = Snapshot();
            if (current == null)
            {
                return null;
            }
            if (current.AccessToken != null && current.AccessToken != stale && !ExpiresSoon(current.AccessToken))
            {
                return current.AccessToken;
            }
            if (current.RefreshToken == null)
            {
                Expire(current);
                return null;
            }
            TokenResponse renewed;
            try
            {
                renewed = await RequestRenewalAsync(current.RefreshToken, ClientIdFor(current.AccessToken, clientId)).ConfigureAwait(false);
            }
            catch (SignInRejected)
            {
                Expire(current);
                return null;
            }
            var next = current with { AccessToken = renewed.AccessToken, RefreshToken = renewed.RefreshToken ?? current.RefreshToken };
            lock (gate)
            {
                // Signed out, or in again, while SoundCloud answered: that choice wins.
                if (!ReferenceEquals(tokens, current))
                {
                    return tokens?.AccessToken;
                }
                tokens = next;
            }
            // The old refresh token no longer works, so the new one must be kept.
            if (store.Save(next) is { } error)
            {
                Debug.WriteLine($"Couldn't save the renewed sign-in: {error}");
            }
            return next.AccessToken;
        }
        finally
        {
            renewal.Release();
        }
    }

    void Expire(AccountTokens current)
    {
        lock (gate)
        {
            if (!ReferenceEquals(tokens, current))
            {
                return;
            }
            tokens = null;
            expiredUsername = current.Username ?? "your account";
        }
        store.Save(null);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// POSTs the refresh token to SoundCloud's token endpoint, as soundcloud.com's server does. Not cancellable: once
    /// SoundCloud has answered, the old refresh token is spent, and dropping the reply would lose the new one.
    /// </summary>
    async Task<TokenResponse> RequestRenewalAsync(string refreshToken, string clientId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
            }),
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        HttpResponseMessage response;
        try
        {
            response = await send(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("secure.soundcloud.com didn't answer for 30 seconds. Check your internet connection and try again.");
        }
        using (response)
        {
            var body = await response.Content.ReadAsByteArrayAsync(CancellationToken.None).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            // OAuth reports a spent, revoked or unknown refresh token as 400 invalid_grant.
            if (status is 400 or 401 or 403)
            {
                throw new SignInRejected();
            }
            if (status is < 200 or >= 300)
            {
                // Fails the track (Retry Failed works) rather than quietly downloading the free stream instead.
                throw new SignInException($"SoundCloud's sign-in service answered HTTP {status}, so the sign-in couldn't be renewed. Try again in a while.");
            }
            var reply = SCJson.Decode<TokenReply>(body);
            if (string.IsNullOrEmpty(reply.AccessToken))
            {
                throw SCException.BadResponse("SoundCloud's sign-in reply had no access token.");
            }
            return new TokenResponse(reply.AccessToken, Strings.NonEmpty(reply.RefreshToken));
        }
    }

    async Task<string> UsernameAsync(string accessToken, string clientId, CancellationToken cancellation)
    {
        var url = Net.AppendingQuery(new[] { ("client_id", clientId) }, new Uri(SoundCloudClient.ApiBase, "me"));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Authorization", "OAuth " + accessToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        HttpResponseMessage response;
        try
        {
            response = await send(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException("api-v2.soundcloud.com didn't answer for 30 seconds. Check your internet connection and try again.");
        }
        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is 401 or 403)
            {
                throw new SignInException("SoundCloud didn't accept this token. Copy a fresh oauth_token value: it is only valid for a day.");
            }
            Net.EnsureSuccess(response);
            var me = SCJson.Decode<SCUser>(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false));
            return Strings.NonEmpty(me.Username) ?? "your account";
        }
    }

    bool ExpiresSoon(string accessToken) => Expiry(accessToken) is { } expiry && expiry - RenewalMargin <= clock();

    /// <summary>The web player renews with the client id its token was issued to; the scraped one otherwise.</summary>
    static string ClientIdFor(string? accessToken, string fallback) =>
        accessToken != null && JwtClaim(accessToken, "client_id") is { Length: > 0 } id ? id : fallback;

    /// <summary>
    /// The token in what was pasted: the bare cookie value, "name=value" from a cookie header, "OAuth value", or a row
    /// copied from the browser's cookie table. Null when nothing was pasted.
    /// </summary>
    public static string? PastedToken(string text, string cookieName)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }
        string value;
        if (TextMatch.FirstCapture(Regex.Escape(cookieName) + @"=([^;\s]+)", trimmed) is { } fromHeader)
        {
            value = fromHeader;
        }
        else
        {
            var parts = trimmed.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var named = Array.IndexOf(parts, cookieName);
            value = named >= 0 && named + 1 < parts.Length ? parts[named + 1]
                : parts.Length == 2 && parts[0].Equals("OAuth", StringComparison.OrdinalIgnoreCase) ? parts[1]
                : parts.OrderByDescending(part => part.Length).First();
        }
        value = Uri.UnescapeDataString(value.Trim('"'));
        if (!Regex.IsMatch(value, @"^[A-Za-z0-9._~+/=\-]{16,}$"))
        {
            throw new SignInException($"That doesn't look like the {cookieName} value. Copy just the Value column of that cookie.");
        }
        return value;
    }

    /// <summary>The "exp" claim of a JWT access token; null for tokens that aren't JWTs.</summary>
    public static DateTimeOffset? Expiry(string token) =>
        JwtClaim(token, "exp") is { } exp && long.TryParse(exp, out var seconds) ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    static string? JwtClaim(string token, string name)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            return null;
        }
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var json = JsonDocument.Parse(Convert.FromBase64String(payload));
            if (!json.RootElement.TryGetProperty(name, out var claim))
            {
                return null;
            }
            return claim.ValueKind == JsonValueKind.String ? claim.GetString() : claim.GetRawText();
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            return null;
        }
    }

    sealed class SignInRejected : Exception
    {
    }

    sealed record TokenResponse(string AccessToken, string? RefreshToken);

    sealed class TokenReply
    {
        public string? AccessToken { get; init; }
        public string? RefreshToken { get; init; }
    }
}

/// <summary>Keeps the sign-in between launches, encrypted for the Windows user (DPAPI).</summary>
sealed class AccountStore
{
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SoundCloud Downloader sign-in");

    readonly string path;

    public AccountStore(string path)
    {
        this.path = path;
    }

    public AccountTokens? Load()
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            var json = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            var tokens = JsonSerializer.Deserialize<AccountTokens>(json);
            return tokens is { AccessToken: not null } or { RefreshToken: not null } ? tokens : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            // Signed out is the safe fallback; signing in again replaces the file.
            Debug.WriteLine($"Couldn't read the saved sign-in: {error.Message}");
            return null;
        }
    }

    /// <summary>Saves the sign-in, or deletes it for null; returns the error message if that failed.</summary>
    public string? Save(AccountTokens? tokens)
    {
        try
        {
            if (tokens == null)
            {
                File.Delete(path);
                return null;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var encrypted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(tokens), Entropy, DataProtectionScope.CurrentUser);
            // Written whole, then swapped in, so a crash can't leave half a file.
            var partial = path + ".partial";
            File.WriteAllBytes(partial, encrypted);
            File.Move(partial, path, overwrite: true);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return error.Message;
        }
    }
}
