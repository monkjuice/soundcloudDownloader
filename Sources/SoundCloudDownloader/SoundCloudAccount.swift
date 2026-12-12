import Foundation
import Security

enum AccountState: Equatable, Sendable {
    case signedOut
    case signedIn
    /// The sign-in stopped working (expired or revoked); the app uses the free streams until the next sign-in.
    case expired
}

/// What the window shows about the sign-in.
struct AccountStatus: Equatable, Sendable {
    var state: AccountState
    /// Missing when SoundCloud's /me lookup failed during the sign-in.
    var username: String?
    /// When an access-only sign-in stops working; nil when it renews itself or the expiry is unknown.
    var endsAt: Date?

    static let signedOut = AccountStatus(state: .signedOut, username: nil, endsAt: nil)

    var summary: String {
        let name = username ?? "your account"
        switch state {
        case .signedIn:
            var text = "Signed in as \(name): HQ streams (AAC 256 kbps) where SoundCloud has them"
            if let endsAt = endsAt {
                text += ", until \(Self.untilFormatter.string(from: endsAt))"
            }
            return text
        case .expired:
            return "The sign-in for \(name) expired: free streams (AAC 160 kbps) until you sign in again"
        case .signedOut:
            return "Not signed in: free streams (AAC 160 kbps)"
        }
    }

    private static let untilFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.setLocalizedDateFormatFromTemplate("EEE HH:mm")
        return formatter
    }()
}

/// A signed-in session: soundcloud.com's own web tokens. Either token may be missing.
struct AccountTokens: Codable, Equatable {
    var accessToken: String?
    var refreshToken: String?
    var username: String?
}

/// A sign-in that SoundCloud refused, or that the person pasted wrongly; the message is for them.
struct SignInError: LocalizedError, Equatable {
    let message: String

    var errorDescription: String? { message }
}

/// Where the sign-in is kept between launches.
protocol AccountStoring: AnyObject {
    func load() -> AccountTokens?
    /// Saves the sign-in, or deletes it for nil; returns the error message if that failed.
    func save(_ tokens: AccountTokens?) -> String?
}

/// The optional SoundCloud sign-in. Signed in, api-v2 also lists the HQ streams (AAC 256 kbps) the account's plan
/// includes, and `StreamSelector` picks them. The tokens are the soundcloud.com web player's own: an access token
/// (a JWT valid for 24 hours, sent as "Authorization: OAuth …" to api-v2 only) and, optionally, the refresh token
/// that renews it. Every renewal returns a new refresh token and retires the old one, so the app needs a session of
/// its own (signed in from a private browser window) rather than the browser's everyday one.
actor SoundCloudAccount {
    typealias Send = (URLRequest) async throws -> (Data, URLResponse)

    static let tokenEndpoint = URL(string: "https://secure.soundcloud.com/oauth/token")!
    /// Renew this long before the access token expires, so a long playlist doesn't run into the expiry.
    private static let renewalMargin: TimeInterval = 5 * 60

    /// The state at launch, for the window's first look; later changes arrive through `onChange`.
    let initialStatus: AccountStatus

    private let store: AccountStoring
    private let send: Send
    private let clock: () -> Date
    private let onChange: (AccountStatus) -> Void
    private var tokens: AccountTokens?
    private var expiredUsername: String?
    private var renewalTask: Task<String?, Error>?

    /// - Parameter onChange: called with the new status after every sign-in, sign-out and expiry, on the account's
    ///   own executor (not the main thread).
    init(
        store: AccountStoring,
        send: @escaping Send = { request in try await Net.session.data(for: request) },
        clock: @escaping () -> Date = { Date() },
        onChange: @escaping (AccountStatus) -> Void = { _ in }
    ) {
        self.store = store
        self.send = send
        self.clock = clock
        self.onChange = onChange
        let loaded = store.load()
        tokens = loaded
        initialStatus = Self.status(tokens: loaded, expiredUsername: nil)
    }

    var status: AccountStatus {
        Self.status(tokens: tokens, expiredUsername: expiredUsername)
    }

    /// The access token to send with an API request, renewed first if it is about to expire. Nil when signed out,
    /// or when the sign-in can't be renewed any more (then the status becomes `.expired`).
    func accessToken(clientID: String) async throws -> String? {
        guard let current = tokens else { return nil }
        if let access = current.accessToken, !expiresSoon(access) {
            return access
        }
        return try await renew(replacing: current.accessToken, clientID: clientID)
    }

    /// The API refused `token`: returns a renewed token, or nil to carry on signed out.
    func rejected(_ token: String, clientID: String) async throws -> String? {
        try await renew(replacing: token, clientID: clientID)
    }

    /// Signs in with pasted cookie values. A refresh token is renewed right away, which checks it and gives the app
    /// tokens of its own; an access token alone is checked with /me. Returns a warning if the sign-in couldn't be saved.
    func signIn(refreshText: String, accessText: String, clientID: String) async throws -> String? {
        let refresh = try Self.pastedToken(refreshText, cookieName: "oauth_refresh_token")
        let access = try Self.pastedToken(accessText, cookieName: "oauth_token")
        guard let refreshToken = refresh else {
            guard let accessToken = access else {
                throw SignInError(message: "Paste the value of oauth_refresh_token or oauth_token from soundcloud.com's cookies.")
            }
            // Only an access token: /me is the check.
            let username = try await self.username(accessToken: accessToken, clientID: clientID)
            return replace(with: AccountTokens(accessToken: accessToken, refreshToken: nil, username: username))
        }
        let renewalClientID = Self.clientID(for: access, fallback: clientID)
        let renewed: TokenResponse
        do {
            // A task of its own, so closing the sign-in sheet doesn't cancel it (see `requestRenewal`).
            let renewal: Task<TokenResponse, Error> = Task {
                try await self.requestRenewal(refreshToken: refreshToken, clientID: renewalClientID)
            }
            renewed = try await renewal.value
        } catch is RenewalRejected {
            throw SignInError(message: "SoundCloud didn't accept this refresh token. It works only once: sign in again in a private window and copy the new oauth_refresh_token.")
        }
        // The pasted refresh token is spent now, so keep the new tokens before anything else can fail.
        let signedIn = AccountTokens(accessToken: renewed.accessToken, refreshToken: renewed.refreshToken ?? refreshToken, username: nil)
        var warning = replace(with: signedIn)
        do {
            let username = try await self.username(accessToken: renewed.accessToken, clientID: clientID)
            if tokens == signedIn {
                var named = signedIn
                named.username = username
                warning = replace(with: named) ?? warning
            }
        } catch {
            // Signed in all the same; only the name shown in the window is missing.
            NSLog("Couldn't look up the SoundCloud account name: %@", error.localizedDescription)
        }
        return warning
    }

    func signOut() {
        tokens = nil
        expiredUsername = nil
        if let error = store.save(nil) {
            NSLog("Couldn't delete the saved SoundCloud sign-in: %@", error)
        }
        onChange(status)
    }

    /// Makes `next` the sign-in and saves it; returns a warning if saving failed.
    private func replace(with next: AccountTokens) -> String? {
        tokens = next
        expiredUsername = nil
        let saveError = store.save(next)
        onChange(status)
        return saveError.map { "Signed in, but the sign-in couldn't be saved for next time: \($0)" }
    }

    /// Replaces `stale` (the access token the caller saw) with a renewed one. Concurrent callers share one renewal.
    private func renew(replacing stale: String?, clientID: String) async throws -> String? {
        if let running = renewalTask {
            return try await running.value
        }
        // A task of its own: once SoundCloud has answered, the old refresh token is spent, so a download being
        // stopped mustn't drop the reply.
        let task: Task<String?, Error> = Task {
            try await self.performRenewal(replacing: stale, clientID: clientID)
        }
        renewalTask = task
        defer { renewalTask = nil }
        return try await task.value
    }

    private func performRenewal(replacing stale: String?, clientID: String) async throws -> String? {
        guard let current = tokens else { return nil }
        if let access = current.accessToken, access != stale, !expiresSoon(access) {
            return access
        }
        guard let refreshToken = current.refreshToken else {
            expire(current)
            return nil
        }
        let renewed: TokenResponse
        do {
            renewed = try await requestRenewal(refreshToken: refreshToken, clientID: Self.clientID(for: current.accessToken, fallback: clientID))
        } catch is RenewalRejected {
            expire(current)
            return nil
        }
        // Signed out, or in again, while SoundCloud answered: that choice wins.
        guard tokens == current else { return tokens?.accessToken }
        var next = current
        next.accessToken = renewed.accessToken
        next.refreshToken = renewed.refreshToken ?? refreshToken
        tokens = next
        // The old refresh token no longer works, so the new one must be kept.
        if let error = store.save(next) {
            NSLog("Couldn't save the renewed SoundCloud sign-in: %@", error)
        }
        return renewed.accessToken
    }

    private func expire(_ current: AccountTokens) {
        guard tokens == current else { return }
        tokens = nil
        expiredUsername = current.username ?? "your account"
        _ = store.save(nil)
        onChange(status)
    }

    /// POSTs the refresh token to SoundCloud's token endpoint, as soundcloud.com's server does.
    private func requestRenewal(refreshToken: String, clientID: String) async throws -> TokenResponse {
        var request = URLRequest(url: Self.tokenEndpoint, timeoutInterval: 30)
        request.httpMethod = "POST"
        request.setValue("application/x-www-form-urlencoded", forHTTPHeaderField: "Content-Type")
        let form = [("client_id", clientID), ("grant_type", "refresh_token"), ("refresh_token", refreshToken)]
        request.httpBody = Data(form.map { "\(Net.strictlyEncoded($0.0))=\(Net.strictlyEncoded($0.1))" }.joined(separator: "&").utf8)
        let (data, response) = try await send(request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        // OAuth reports a spent, revoked or unknown refresh token as 400 invalid_grant.
        if status == 400 || status == 401 || status == 403 {
            throw RenewalRejected()
        }
        guard (200..<300).contains(status) else {
            // Fails the track (Retry Failed works) rather than quietly downloading the free stream instead.
            throw SignInError(message: "SoundCloud's sign-in service answered HTTP \(status), so the sign-in couldn't be renewed. Try again in a while.")
        }
        let reply = try SCJSON.decode(TokenReply.self, from: data)
        guard let accessToken = nonEmpty(reply.accessToken) else {
            throw SCError.badResponse("SoundCloud's sign-in reply had no access token.")
        }
        return TokenResponse(accessToken: accessToken, refreshToken: nonEmpty(reply.refreshToken))
    }

    private func username(accessToken: String, clientID: String) async throws -> String {
        let url = Net.appendingQuery([("client_id", clientID)], to: SoundCloudClient.apiBase.appendingPathComponent("me"))
        var request = URLRequest(url: url, timeoutInterval: 30)
        request.setValue("OAuth \(accessToken)", forHTTPHeaderField: "Authorization")
        let (data, response) = try await send(request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        if status == 401 || status == 403 {
            throw SignInError(message: "SoundCloud didn't accept this token. Copy a fresh oauth_token value: it is only valid for a day.")
        }
        guard (200..<300).contains(status) else { throw SCError.http(status) }
        return nonEmpty(try SCJSON.decode(SCUser.self, from: data).username) ?? "your account"
    }

    private func expiresSoon(_ accessToken: String) -> Bool {
        guard let expiry = Self.expiry(of: accessToken) else { return false }
        return expiry.addingTimeInterval(-Self.renewalMargin) <= clock()
    }

    private static func status(tokens: AccountTokens?, expiredUsername: String?) -> AccountStatus {
        guard let tokens = tokens else {
            return expiredUsername == nil ? .signedOut : AccountStatus(state: .expired, username: expiredUsername, endsAt: nil)
        }
        var endsAt: Date?
        if tokens.refreshToken == nil, let access = tokens.accessToken {
            endsAt = expiry(of: access)
        }
        return AccountStatus(state: .signedIn, username: tokens.username, endsAt: endsAt)
    }

    /// The web player renews with the client id its token was issued to; the scraped one otherwise.
    private static func clientID(for accessToken: String?, fallback: String) -> String {
        guard let token = accessToken, let id = jwtClaim(token, "client_id"), !id.isEmpty else { return fallback }
        return id
    }

    /// The token in what was pasted: the bare cookie value, "name=value" from a cookie header, "OAuth value", or a
    /// row copied from the browser's cookie table. Nil when nothing was pasted.
    static func pastedToken(_ text: String, cookieName: String) throws -> String? {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        var value: String
        if let fromHeader = TextMatch.firstCapture(of: NSRegularExpression.escapedPattern(for: cookieName) + #"=([^;\s]+)"#, in: trimmed) {
            value = fromHeader
        } else {
            let parts = trimmed.components(separatedBy: CharacterSet(charactersIn: " \t\r\n")).filter { !$0.isEmpty }
            if let named = parts.firstIndex(of: cookieName), named + 1 < parts.count {
                value = parts[named + 1]
            } else if parts.count == 2, parts[0].caseInsensitiveCompare("OAuth") == .orderedSame {
                value = parts[1]
            } else {
                value = parts.max { $0.count < $1.count } ?? trimmed
            }
        }
        value = value.trimmingCharacters(in: CharacterSet(charactersIn: "\""))
        value = value.removingPercentEncoding ?? value
        guard TextMatch.firstCapture(of: #"^([A-Za-z0-9._~+/=-]{16,})$"#, in: value) != nil else {
            throw SignInError(message: "That doesn't look like the \(cookieName) value. Copy just the Value column of that cookie.")
        }
        return value
    }

    /// The "exp" claim of a JWT access token; nil for tokens that aren't JWTs.
    static func expiry(of token: String) -> Date? {
        guard let exp = jwtClaim(token, "exp"), let seconds = Double(exp) else { return nil }
        return Date(timeIntervalSince1970: seconds)
    }

    private static func jwtClaim(_ token: String, _ name: String) -> String? {
        let parts = token.components(separatedBy: ".")
        guard parts.count == 3 else { return nil }
        var payload = parts[1].replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        payload += String(repeating: "=", count: (4 - payload.count % 4) % 4)
        guard
            let data = Data(base64Encoded: payload),
            let object = try? JSONSerialization.jsonObject(with: data),
            let claims = object as? [String: Any],
            let claim = claims[name]
        else {
            return nil
        }
        if let text = claim as? String {
            return text
        }
        return (claim as? NSNumber)?.stringValue
    }

    private struct RenewalRejected: Error {}

    private struct TokenResponse: Sendable {
        let accessToken: String
        let refreshToken: String?
    }

    private struct TokenReply: Decodable {
        let accessToken: String?
        let refreshToken: String?
    }
}

/// Keeps the sign-in between launches in the login keychain, as the password item "SoundCloud Downloader sign-in".
final class KeychainAccountStore: AccountStoring {
    struct KeychainError: LocalizedError {
        let status: OSStatus

        var errorDescription: String? {
            (SecCopyErrorMessageString(status, nil) as String?) ?? "Keychain error \(status)."
        }
    }

    private let service: String

    init(service: String = "SoundCloud Downloader sign-in") {
        self.service = service
    }

    private var item: [String: Any] {
        [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: "soundcloud.com",
        ]
    }

    func load() -> AccountTokens? {
        var query = item
        query[kSecReturnData as String] = true
        query[kSecMatchLimit as String] = kSecMatchLimitOne
        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        guard status == errSecSuccess, let data = result as? Data else {
            if status != errSecItemNotFound {
                NSLog("Couldn't read the saved SoundCloud sign-in: %@", KeychainError(status: status).localizedDescription)
            }
            return nil
        }
        // Signed out is the safe fallback; signing in again replaces the item.
        guard let tokens = try? JSONDecoder().decode(AccountTokens.self, from: data), tokens.accessToken != nil || tokens.refreshToken != nil else {
            return nil
        }
        return tokens
    }

    func save(_ tokens: AccountTokens?) -> String? {
        do {
            try write(tokens)
            return nil
        } catch {
            return error.localizedDescription
        }
    }

    func write(_ tokens: AccountTokens?) throws {
        guard let tokens = tokens else {
            let status = SecItemDelete(item as CFDictionary)
            guard status == errSecSuccess || status == errSecItemNotFound else { throw KeychainError(status: status) }
            return
        }
        let data = try JSONEncoder().encode(tokens)
        var status = SecItemUpdate(item as CFDictionary, [kSecValueData as String: data] as CFDictionary)
        if status == errSecItemNotFound {
            var add = item
            add[kSecValueData as String] = data
            add[kSecAttrLabel as String] = service
            status = SecItemAdd(add as CFDictionary, nil)
        }
        guard status == errSecSuccess else { throw KeychainError(status: status) }
    }
}
