using System.Net;
using System.Text;

namespace SoundCloudDownloader.Tests;

[TestClass]
public sealed class AccountTests
{
    const string WebClientId = "abcdefghijklmnopqrstuvwxyzABCDEF";
    static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void ReadsTheTokenFromWhateverWasPasted()
    {
        Assert.AreEqual("abcDEF1234567890xyz", SoundCloudAccount.PastedToken("  abcDEF1234567890xyz \r\n", "oauth_token"));
        Assert.AreEqual("Rt_abcdefghijklmnop", SoundCloudAccount.PastedToken("sc_anonymous_id=1; oauth_refresh_token=Rt_abcdefghijklmnop; other=2", "oauth_refresh_token"));
        Assert.AreEqual("2-123456-7890-AbCdEfGhIj", SoundCloudAccount.PastedToken("OAuth 2-123456-7890-AbCdEfGhIj", "oauth_token"));
        Assert.AreEqual("eyJhbGciOi.payloadpart.signature", SoundCloudAccount.PastedToken(
            "oauth_token\teyJhbGciOi.payloadpart.signature\t.soundcloud.com\t/\t2026-12-13T11:12:00.000Z\t861", "oauth_token"));
        Assert.AreEqual("abc+defghijklmnopq", SoundCloudAccount.PastedToken("abc%2Bdefghijklmnopq", "oauth_refresh_token"));
        Assert.IsNull(SoundCloudAccount.PastedToken("   ", "oauth_token"));
        Assert.ThrowsException<SignInException>(() => SoundCloudAccount.PastedToken("no!", "oauth_token"));
    }

    [TestMethod]
    public void ReadsTheExpiryOfAJwtAccessToken()
    {
        Assert.AreEqual(Now.AddHours(24), SoundCloudAccount.Expiry(Jwt(Now.AddHours(24))));
        Assert.IsNull(SoundCloudAccount.Expiry("2-123456-7890-AbCdEfGhIj"));
        Assert.IsNull(SoundCloudAccount.Expiry("not.a.jwt"));
    }

    [TestMethod]
    public void KeepsTheSignInEncrypted()
    {
        using var folder = new TemporaryFolder();
        var store = new AccountStore(folder.File("account.dat"));
        var tokens = new AccountTokens(Jwt(Now.AddHours(24)), "refresh-token-1234567890", "dj test");

        Assert.IsNull(store.Save(tokens));

        Assert.AreEqual(tokens, store.Load());
        var onDisk = Encoding.UTF8.GetString(File.ReadAllBytes(folder.File("account.dat")));
        StringAssert.DoesNotMatch(onDisk, new System.Text.RegularExpressions.Regex("refresh-token-1234567890"));
        Assert.IsNull(store.Save(null));
        Assert.IsNull(store.Load());
    }

    [TestMethod]
    public async Task UsesAValidAccessTokenAsItIs()
    {
        using var folder = new TemporaryFolder();
        var access = Jwt(Now.AddHours(1));
        var server = new FakeServer();
        var account = Account(folder, new AccountTokens(access, "refresh-token-1234567890", "dj test"), server);

        Assert.AreEqual(access, await account.AccessTokenAsync(WebClientId, CancellationToken.None));
        Assert.AreEqual(0, server.Requests.Count);
    }

    [TestMethod]
    public async Task RenewsAnExpiringTokenOnceAndKeepsTheNewRefreshToken()
    {
        using var folder = new TemporaryFolder();
        var renewed = Jwt(Now.AddHours(24));
        var server = new FakeServer(delay: TimeSpan.FromMilliseconds(50));
        server.Reply(HttpStatusCode.OK, $$"""{"access_token":"{{renewed}}","refresh_token":"refresh-token-two-1234567","expires_in":86399}""");
        var account = Account(folder, new AccountTokens(Jwt(Now.AddMinutes(2), clientId: "issuedToThisClientId0123456789ab"), "refresh-token-one-1234567", "dj test"), server);

        var tokens = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => account.AccessTokenAsync(WebClientId, CancellationToken.None)));

        CollectionAssert.AreEqual(new[] { renewed, renewed, renewed }, tokens);
        Assert.AreEqual(1, server.Requests.Count, "concurrent downloads share one renewal");
        var request = server.Requests[0];
        Assert.AreEqual("POST " + SoundCloudAccount.TokenEndpoint.AbsoluteUri, request.Line);
        StringAssert.Contains(request.Body, "grant_type=refresh_token");
        StringAssert.Contains(request.Body, "refresh_token=refresh-token-one-1234567");
        StringAssert.Contains(request.Body, "client_id=issuedToThisClientId0123456789ab", "renews with the client id the token was issued to");
        Assert.AreEqual("refresh-token-two-1234567", new AccountStore(folder.File("account.dat")).Load()?.RefreshToken,
            "the old refresh token is spent, so the new one must be saved");
        Assert.AreEqual(AccountState.SignedIn, account.State);
    }

    [TestMethod]
    public async Task FallsBackToTheFreeStreamsWhenTheRefreshTokenIsRefused()
    {
        using var folder = new TemporaryFolder();
        var server = new FakeServer();
        server.Reply(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
        var account = Account(folder, new AccountTokens(Jwt(Now.AddMinutes(-1)), "refresh-token-one-1234567", "dj test"), server);
        var changes = 0;
        account.Changed += (_, _) => changes++;

        Assert.IsNull(await account.AccessTokenAsync(WebClientId, CancellationToken.None));

        Assert.AreEqual(AccountState.Expired, account.State);
        Assert.AreEqual("dj test", account.Username);
        Assert.AreEqual(1, changes);
        Assert.IsNull(new AccountStore(folder.File("account.dat")).Load());
    }

    [TestMethod]
    public async Task AnAccessTokenWithoutRefreshTokenEndsWhenItExpires()
    {
        using var folder = new TemporaryFolder();
        var server = new FakeServer();
        var stillValid = Account(folder, new AccountTokens(Jwt(Now.AddHours(3)), null, "dj test"), server);
        Assert.AreEqual(Now.AddHours(3), stillValid.EndsAt);

        var expired = Account(folder, new AccountTokens(Jwt(Now.AddMinutes(-5)), null, "dj test"), server);
        Assert.IsNull(await expired.AccessTokenAsync(WebClientId, CancellationToken.None));
        Assert.AreEqual(AccountState.Expired, expired.State);
        Assert.AreEqual(0, server.Requests.Count);
    }

    [TestMethod]
    public async Task RenewsATokenTheApiRefused()
    {
        using var folder = new TemporaryFolder();
        var rejected = Jwt(Now.AddHours(10));
        var renewed = Jwt(Now.AddHours(24));
        var server = new FakeServer();
        server.Reply(HttpStatusCode.OK, $$"""{"access_token":"{{renewed}}","refresh_token":"refresh-token-two-1234567"}""");
        var account = Account(folder, new AccountTokens(rejected, "refresh-token-one-1234567", "dj test"), server);

        Assert.AreEqual(renewed, await account.RejectedAsync(rejected, WebClientId, CancellationToken.None));
        Assert.AreEqual(1, server.Requests.Count);
    }

    [TestMethod]
    public async Task SigningOutDuringARenewalStaysSignedOut()
    {
        using var folder = new TemporaryFolder();
        var server = new FakeServer();
        server.Reply(HttpStatusCode.OK, $$"""{"access_token":"{{Jwt(Now.AddHours(24))}}","refresh_token":"refresh-token-two-1234567"}""");
        var account = Account(folder, new AccountTokens(Jwt(Now.AddMinutes(-1)), "refresh-token-one-1234567", "dj test"), server);
        server.BeforeReply = () =>
        {
            account.SignOut();
            return Task.CompletedTask;
        };

        Assert.IsNull(await account.AccessTokenAsync(WebClientId, CancellationToken.None));

        Assert.AreEqual(AccountState.SignedOut, account.State);
        Assert.IsNull(new AccountStore(folder.File("account.dat")).Load(), "the renewal mustn't save the sign-in again");
    }

    [TestMethod]
    public async Task SignsInWithARefreshTokenAndSavesTheRenewedOne()
    {
        using var folder = new TemporaryFolder();
        var renewed = Jwt(Now.AddHours(24));
        var server = new FakeServer();
        server.Reply(HttpStatusCode.OK, $$"""{"access_token":"{{renewed}}","refresh_token":"refresh-token-two-1234567"}""");
        server.Reply(HttpStatusCode.OK, """{"id":1,"username":"dj test","permalink":"dj-test"}""");
        var account = Account(folder, null, server);

        Assert.IsNull(await account.SignInAsync("oauth_refresh_token=refresh-token-one-1234567", "", WebClientId, CancellationToken.None));

        Assert.AreEqual(AccountState.SignedIn, account.State);
        Assert.AreEqual("dj test", account.Username);
        Assert.IsNull(account.EndsAt, "a sign-in with a refresh token renews itself");
        Assert.AreEqual(new AccountTokens(renewed, "refresh-token-two-1234567", "dj test"), new AccountStore(folder.File("account.dat")).Load());
        StringAssert.Contains(server.Requests[0].Body, "client_id=" + WebClientId);
        StringAssert.StartsWith(server.Requests[1].Line, "GET https://api-v2.soundcloud.com/me?client_id=");
        Assert.AreEqual("OAuth " + renewed, server.Requests[1].Authorization);
    }

    [TestMethod]
    public async Task RejectsARefusedAccessToken()
    {
        using var folder = new TemporaryFolder();
        var server = new FakeServer();
        server.Reply(HttpStatusCode.Unauthorized, "{}");
        var account = Account(folder, null, server);

        await Assert.ThrowsExceptionAsync<SignInException>(() =>
            account.SignInAsync("", Jwt(Now.AddHours(20)), WebClientId, CancellationToken.None));
        Assert.AreEqual(AccountState.SignedOut, account.State);
    }

    [TestMethod]
    public void SendsTheSignInOnlyToTheApi()
    {
        Assert.IsTrue(SoundCloudClient.SendsSignInTo(new Uri("https://api-v2.soundcloud.com/media/soundcloud:tracks:1/abc/stream/hls")));
        Assert.IsFalse(SoundCloudClient.SendsSignInTo(new Uri("http://api-v2.soundcloud.com/resolve")));
        Assert.IsFalse(SoundCloudClient.SendsSignInTo(new Uri("https://cf-hls-media.sndcdn.com/playlist/abc.m3u8")));
        Assert.IsFalse(SoundCloudClient.SendsSignInTo(new Uri("https://soundcloud.com/")));
    }

    [TestMethod]
    public void DescribesTheSignInInTheWindow()
    {
        StringAssert.StartsWith(MainForm.AccountText(AccountState.SignedOut, null, null), "Not signed in");
        Assert.AreEqual("Signed in as dj test: HQ streams (AAC 256 kbps) where SoundCloud has them",
            MainForm.AccountText(AccountState.SignedIn, "dj test", null));
        StringAssert.Contains(MainForm.AccountText(AccountState.SignedIn, "dj test", Now.AddHours(3)), ", until ");
        StringAssert.StartsWith(MainForm.AccountText(AccountState.SignedIn, null, null), "Signed in as your account:");
        StringAssert.StartsWith(MainForm.AccountText(AccountState.Expired, "dj test", null), "The sign-in for dj test expired");
    }

    static SoundCloudAccount Account(TemporaryFolder folder, AccountTokens? tokens, FakeServer server)
    {
        var store = new AccountStore(folder.File("account.dat"));
        store.Save(tokens);
        return new SoundCloudAccount(store, server.SendAsync, () => Now);
    }

    /// <summary>An unsigned JWT like SoundCloud's access tokens: only the claims the app reads.</summary>
    static string Jwt(DateTimeOffset expires, string clientId = "")
    {
        static string Part(string json) => Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var claims = clientId.Length > 0
            ? $$"""{"exp":{{expires.ToUnixTimeSeconds()}},"client_id":"{{clientId}}"}"""
            : $$"""{"exp":{{expires.ToUnixTimeSeconds()}}}""";
        return $"{Part("""{"alg":"RS256","typ":"JWT"}""")}.{Part(claims)}.c2lnbmF0dXJl";
    }

    sealed class FakeServer
    {
        readonly Queue<(HttpStatusCode Status, string Body)> replies = new();
        readonly TimeSpan delay;

        public FakeServer(TimeSpan delay = default)
        {
            this.delay = delay;
        }

        public List<(string Line, string Body, string? Authorization)> Requests { get; } = new();

        /// <summary>Runs while a request waits for its reply, to change things at that moment.</summary>
        public Func<Task>? BeforeReply { get; set; }

        public void Reply(HttpStatusCode status, string body) => replies.Enqueue((status, body));

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellation);
            var authorization = request.Headers.TryGetValues("Authorization", out var values) ? values.Single() : null;
            (HttpStatusCode Status, string Body) reply;
            lock (Requests)
            {
                Requests.Add(($"{request.Method} {request.RequestUri!.AbsoluteUri}", body, authorization));
                reply = replies.Dequeue();
            }
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellation);
            }
            if (BeforeReply != null)
            {
                await BeforeReply();
            }
            return new HttpResponseMessage(reply.Status) { Content = new StringContent(reply.Body, Encoding.UTF8, "application/json") };
        }
    }
}
