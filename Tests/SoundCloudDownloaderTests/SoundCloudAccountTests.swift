import Security
import XCTest
@testable import SoundCloudDownloader

final class SoundCloudAccountTests: XCTestCase {
    private let webClientID = "abcdefghijklmnopqrstuvwxyzABCDEF"
    private let now = Date(timeIntervalSince1970: 1_797_076_800) // 2026-12-12 12:00 UTC

    func testReadsTheTokenFromWhateverWasPasted() throws {
        XCTAssertEqual(try SoundCloudAccount.pastedToken("  abcDEF1234567890xyz \r\n", cookieName: "oauth_token"), "abcDEF1234567890xyz")
        XCTAssertEqual(try SoundCloudAccount.pastedToken("sc_anonymous_id=1; oauth_refresh_token=Rt_abcdefghijklmnop; other=2", cookieName: "oauth_refresh_token"), "Rt_abcdefghijklmnop")
        XCTAssertEqual(try SoundCloudAccount.pastedToken("OAuth 2-123456-7890-AbCdEfGhIj", cookieName: "oauth_token"), "2-123456-7890-AbCdEfGhIj")
        XCTAssertEqual(try SoundCloudAccount.pastedToken(
            "oauth_token\teyJhbGciOi.payloadpart.signature\t.soundcloud.com\t/\t2026-12-13T11:12:00.000Z\t861", cookieName: "oauth_token"), "eyJhbGciOi.payloadpart.signature")
        XCTAssertEqual(try SoundCloudAccount.pastedToken("abc%2Bdefghijklmnopq", cookieName: "oauth_refresh_token"), "abc+defghijklmnopq")
        XCTAssertNil(try SoundCloudAccount.pastedToken("   ", cookieName: "oauth_token"))
        XCTAssertThrowsError(try SoundCloudAccount.pastedToken("no!", cookieName: "oauth_token")) { error in
            XCTAssertTrue(error is SignInError)
        }
    }

    func testReadsTheExpiryOfAJWTAccessToken() {
        XCTAssertEqual(SoundCloudAccount.expiry(of: jwt(expires: now.addingTimeInterval(24 * 3600))), now.addingTimeInterval(24 * 3600))
        XCTAssertNil(SoundCloudAccount.expiry(of: "2-123456-7890-AbCdEfGhIj"))
        XCTAssertNil(SoundCloudAccount.expiry(of: "not.a.jwt"))
    }

    func testUsesAValidAccessTokenAsItIs() async throws {
        let access = jwt(expires: now.addingTimeInterval(3600))
        let server = FakeServer()
        let account = makeAccount(AccountTokens(accessToken: access, refreshToken: "refresh-token-1234567890", username: "dj test"), server: server).account

        let token = try await account.accessToken(clientID: webClientID)

        XCTAssertEqual(token, access)
        XCTAssertTrue(server.requests.isEmpty)
    }

    func testRenewsAnExpiringTokenOnceAndKeepsTheNewRefreshToken() async throws {
        let renewed = jwt(expires: now.addingTimeInterval(24 * 3600))
        let server = FakeServer(delay: 50_000_000)
        server.reply(200, #"{"access_token":"\#(renewed)","refresh_token":"refresh-token-two-1234567","expires_in":86399}"#)
        let expiring = jwt(expires: now.addingTimeInterval(120), clientID: "issuedToThisClientId0123456789ab")
        let (account, store) = makeAccount(AccountTokens(accessToken: expiring, refreshToken: "refresh-token-one-1234567", username: "dj test"), server: server)

        async let first = account.accessToken(clientID: webClientID)
        async let second = account.accessToken(clientID: webClientID)
        async let third = account.accessToken(clientID: webClientID)
        let tokens = try await [first, second, third]

        XCTAssertEqual(tokens, [renewed, renewed, renewed])
        XCTAssertEqual(server.requests.count, 1, "concurrent downloads share one renewal")
        let request = try XCTUnwrap(server.requests.first)
        XCTAssertEqual(request.line, "POST \(SoundCloudAccount.tokenEndpoint.absoluteString)")
        XCTAssertTrue(request.body.contains("grant_type=refresh_token"))
        XCTAssertTrue(request.body.contains("refresh_token=refresh-token-one-1234567"))
        XCTAssertTrue(request.body.contains("client_id=issuedToThisClientId0123456789ab"), "renews with the client id the token was issued to")
        XCTAssertEqual(store.tokens?.refreshToken, "refresh-token-two-1234567", "the old refresh token is spent, so the new one must be saved")
        let state = await account.status.state
        XCTAssertEqual(state, .signedIn)
    }

    func testFallsBackToTheFreeStreamsWhenTheRefreshTokenIsRefused() async throws {
        let server = FakeServer()
        server.reply(400, #"{"error":"invalid_grant"}"#)
        let changes = ChangeLog()
        let (account, store) = makeAccount(
            AccountTokens(accessToken: jwt(expires: now.addingTimeInterval(-60)), refreshToken: "refresh-token-one-1234567", username: "dj test"),
            server: server, changes: changes)

        let token = try await account.accessToken(clientID: webClientID)

        XCTAssertNil(token)
        let status = await account.status
        XCTAssertEqual(status, AccountStatus(state: .expired, username: "dj test", endsAt: nil))
        XCTAssertEqual(changes.statuses, [status])
        XCTAssertNil(store.tokens)
    }

    func testAnAccessTokenWithoutRefreshTokenEndsWhenItExpires() async throws {
        let server = FakeServer()
        let stillValid = makeAccount(AccountTokens(accessToken: jwt(expires: now.addingTimeInterval(3 * 3600)), refreshToken: nil, username: "dj test"), server: server).account
        let endsAt = await stillValid.initialStatus.endsAt
        XCTAssertEqual(endsAt, now.addingTimeInterval(3 * 3600))

        let expired = makeAccount(AccountTokens(accessToken: jwt(expires: now.addingTimeInterval(-300)), refreshToken: nil, username: "dj test"), server: server).account
        let token = try await expired.accessToken(clientID: webClientID)

        XCTAssertNil(token)
        let state = await expired.status.state
        XCTAssertEqual(state, .expired)
        XCTAssertTrue(server.requests.isEmpty)
    }

    func testRenewsATokenTheAPIRefused() async throws {
        let rejected = jwt(expires: now.addingTimeInterval(10 * 3600))
        let renewed = jwt(expires: now.addingTimeInterval(24 * 3600))
        let server = FakeServer()
        server.reply(200, #"{"access_token":"\#(renewed)","refresh_token":"refresh-token-two-1234567"}"#)
        let account = makeAccount(AccountTokens(accessToken: rejected, refreshToken: "refresh-token-one-1234567", username: "dj test"), server: server).account

        let token = try await account.rejected(rejected, clientID: webClientID)

        XCTAssertEqual(token, renewed)
        XCTAssertEqual(server.requests.count, 1)
    }

    func testSigningOutDuringARenewalStaysSignedOut() async throws {
        let server = FakeServer()
        server.reply(200, #"{"access_token":"\#(jwt(expires: now.addingTimeInterval(24 * 3600)))","refresh_token":"refresh-token-two-1234567"}"#)
        let (account, store) = makeAccount(
            AccountTokens(accessToken: jwt(expires: now.addingTimeInterval(-60)), refreshToken: "refresh-token-one-1234567", username: "dj test"),
            server: server)
        server.beforeReply = { await account.signOut() }

        let token = try await account.accessToken(clientID: webClientID)

        XCTAssertNil(token)
        let state = await account.status.state
        XCTAssertEqual(state, .signedOut)
        XCTAssertNil(store.tokens, "the renewal mustn't save the sign-in again")
    }

    func testSignsInWithARefreshTokenAndSavesTheRenewedOne() async throws {
        let renewed = jwt(expires: now.addingTimeInterval(24 * 3600))
        let server = FakeServer()
        server.reply(200, #"{"access_token":"\#(renewed)","refresh_token":"refresh-token-two-1234567"}"#)
        server.reply(200, #"{"id":1,"username":"dj test","permalink":"dj-test"}"#)
        let (account, store) = makeAccount(nil, server: server)

        let warning = try await account.signIn(refreshText: "oauth_refresh_token=refresh-token-one-1234567", accessText: "", clientID: webClientID)

        XCTAssertNil(warning)
        let status = await account.status
        XCTAssertEqual(status, AccountStatus(state: .signedIn, username: "dj test", endsAt: nil), "a sign-in with a refresh token renews itself")
        XCTAssertEqual(store.tokens, AccountTokens(accessToken: renewed, refreshToken: "refresh-token-two-1234567", username: "dj test"))
        XCTAssertEqual(server.requests.count, 2)
        XCTAssertTrue(server.requests[0].body.contains("client_id=\(webClientID)"))
        XCTAssertTrue(server.requests[1].line.hasPrefix("GET https://api-v2.soundcloud.com/me?client_id="))
        XCTAssertEqual(server.requests[1].authorization, "OAuth \(renewed)")
    }

    func testRejectsARefusedAccessToken() async throws {
        let server = FakeServer()
        server.reply(401, "{}")
        let account = makeAccount(nil, server: server).account

        do {
            _ = try await account.signIn(refreshText: "", accessText: jwt(expires: now.addingTimeInterval(20 * 3600)), clientID: webClientID)
            XCTFail("a refused token mustn't sign in")
        } catch {
            XCTAssertTrue(error is SignInError)
        }
        let state = await account.status.state
        XCTAssertEqual(state, .signedOut)
    }

    func testSendsTheSignInOnlyToTheAPI() {
        XCTAssertTrue(SoundCloudClient.sendsSignIn(to: URL(string: "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/abc/stream/hls")!))
        XCTAssertFalse(SoundCloudClient.sendsSignIn(to: URL(string: "http://api-v2.soundcloud.com/resolve")!))
        XCTAssertFalse(SoundCloudClient.sendsSignIn(to: URL(string: "https://cf-hls-media.sndcdn.com/playlist/abc.m3u8")!))
        XCTAssertFalse(SoundCloudClient.sendsSignIn(to: URL(string: "https://soundcloud.com/")!))
    }

    func testDescribesTheSignInInTheWindow() {
        XCTAssertTrue(AccountStatus.signedOut.summary.hasPrefix("Not signed in"))
        XCTAssertEqual(AccountStatus(state: .signedIn, username: "dj test", endsAt: nil).summary,
                       "Signed in as dj test: HQ streams (AAC 256 kbps) where SoundCloud has them")
        XCTAssertTrue(AccountStatus(state: .signedIn, username: "dj test", endsAt: now).summary.contains(", until "))
        XCTAssertTrue(AccountStatus(state: .signedIn, username: nil, endsAt: nil).summary.hasPrefix("Signed in as your account:"))
        XCTAssertTrue(AccountStatus(state: .expired, username: "dj test", endsAt: nil).summary.hasPrefix("The sign-in for dj test expired"))
    }

    func testKeepsTheSignInInTheKeychain() throws {
        let store = KeychainAccountStore(service: "SoundCloud Downloader tests \(UUID().uuidString)")
        let tokens = AccountTokens(accessToken: jwt(expires: now), refreshToken: "refresh-token-1234567890", username: "dj test")
        do {
            try store.write(tokens)
        } catch let error as KeychainAccountStore.KeychainError where [errSecInteractionNotAllowed, errSecNotAvailable, errSecNoSuchKeychain].contains(error.status) {
            throw XCTSkip("No keychain to write to here: \(error.localizedDescription)")
        }
        addTeardownBlock { _ = store.save(nil) }

        XCTAssertEqual(store.load(), tokens)
        var renewed = tokens
        renewed.refreshToken = "refresh-token-two-1234567"
        XCTAssertNil(store.save(renewed))
        XCTAssertEqual(store.load(), renewed, "saving again replaces the item")
        XCTAssertNil(store.save(nil))
        XCTAssertNil(store.load())
    }

    // MARK: - Helpers

    private func makeAccount(_ tokens: AccountTokens?, server: FakeServer, changes: ChangeLog? = nil) -> (account: SoundCloudAccount, store: MemoryStore) {
        let store = MemoryStore(tokens)
        let fixedNow = now
        let account = SoundCloudAccount(
            store: store,
            send: { request in try await server.send(request) },
            clock: { fixedNow },
            onChange: { status in changes?.record(status) }
        )
        return (account, store)
    }

    /// An unsigned JWT like SoundCloud's access tokens: only the claims the app reads.
    private func jwt(expires: Date, clientID: String = "") -> String {
        func part(_ json: String) -> String {
            Data(json.utf8).base64EncodedString()
                .replacingOccurrences(of: "=", with: "")
                .replacingOccurrences(of: "+", with: "-")
                .replacingOccurrences(of: "/", with: "_")
        }
        let exp = Int(expires.timeIntervalSince1970)
        let claims = clientID.isEmpty ? #"{"exp":\#(exp)}"# : #"{"exp":\#(exp),"client_id":"\#(clientID)"}"#
        return "\(part(#"{"alg":"RS256","typ":"JWT"}"#)).\(part(claims)).c2lnbmF0dXJl"
    }
}

/// Answers the account's requests with canned replies, and remembers what was asked.
private final class FakeServer {
    struct Request {
        let line: String
        let body: String
        let authorization: String?
    }

    private let lock = NSLock()
    private let delay: UInt64
    private var replies: [(status: Int, body: String)] = []
    private var recorded: [Request] = []

    /// Runs while a request waits for its reply, to change things at that moment.
    var beforeReply: (() async -> Void)?

    init(delay: UInt64 = 0) {
        self.delay = delay
    }

    var requests: [Request] {
        lock.lock()
        defer { lock.unlock() }
        return recorded
    }

    func reply(_ status: Int, _ body: String) {
        lock.lock()
        defer { lock.unlock() }
        replies.append((status, body))
    }

    func send(_ request: URLRequest) async throws -> (Data, URLResponse) {
        let reply = record(request)
        if delay > 0 {
            try await Task.sleep(nanoseconds: delay)
        }
        if let beforeReply = beforeReply {
            await beforeReply()
        }
        let response = try XCTUnwrap(HTTPURLResponse(url: try XCTUnwrap(request.url), statusCode: reply.status, httpVersion: nil, headerFields: nil))
        return (Data(reply.body.utf8), response)
    }

    private func record(_ request: URLRequest) -> (status: Int, body: String) {
        lock.lock()
        defer { lock.unlock() }
        recorded.append(Request(
            line: "\(request.httpMethod ?? "GET") \(request.url?.absoluteString ?? "")",
            body: String(decoding: request.httpBody ?? Data(), as: UTF8.self),
            authorization: request.value(forHTTPHeaderField: "Authorization")
        ))
        return replies.isEmpty ? (500, "") : replies.removeFirst()
    }
}

private final class MemoryStore: AccountStoring {
    private let lock = NSLock()
    private var saved: AccountTokens?

    init(_ tokens: AccountTokens?) {
        saved = tokens
    }

    var tokens: AccountTokens? {
        lock.lock()
        defer { lock.unlock() }
        return saved
    }

    func load() -> AccountTokens? {
        tokens
    }

    func save(_ tokens: AccountTokens?) -> String? {
        lock.lock()
        defer { lock.unlock() }
        saved = tokens
        return nil
    }
}

private final class ChangeLog {
    private let lock = NSLock()
    private var recorded: [AccountStatus] = []

    var statuses: [AccountStatus] {
        lock.lock()
        defer { lock.unlock() }
        return recorded
    }

    func record(_ status: AccountStatus) {
        lock.lock()
        defer { lock.unlock() }
        recorded.append(status)
    }
}
