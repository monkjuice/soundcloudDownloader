import Foundation

enum ResolvedLink {
    case track(SCTrack)
    case playlist(SCPlaylist)
    case unsupported(kind: String)
}

struct PlaylistEntry {
    let id: Int
    /// nil when SoundCloud no longer returns the track (deleted, private or blocked).
    let track: SCTrack?
}

/// Talks to api-v2.soundcloud.com the way soundcloud.com's own web player does: with the public
/// "client_id" embedded in the site's JavaScript, and the person's sign-in when they gave one
/// (`SoundCloudAccount`). No registered API key.
actor SoundCloudClient {
    static let apiBase = URL(string: "https://api-v2.soundcloud.com/")!
    private static let clientIDDefaultsKey = "SoundCloudWebClientID"

    private let session: URLSession
    private let account: SoundCloudAccount?
    private var clientID: String?
    private var clientIDTask: Task<String, Error>?

    /// - Parameter account: the sign-in to send with API requests; nil for anonymous requests only.
    init(session: URLSession = Net.session, account: SoundCloudAccount? = nil) {
        self.session = session
        self.account = account
        self.clientID = UserDefaults.standard.string(forKey: SoundCloudClient.clientIDDefaultsKey)
    }

    /// Signs `account` in with pasted cookie values; see `SoundCloudAccount.signIn`.
    func signIn(refreshText: String, accessText: String) async throws -> String? {
        guard let account = account else {
            preconditionFailure("This client has no account to sign in.")
        }
        let id = try await currentClientID()
        return try await account.signIn(refreshText: refreshText, accessText: accessText, clientID: id)
    }

    /// The sign-in only ever goes to SoundCloud's API over HTTPS, never to media or other hosts.
    static func sendsSignIn(to url: URL) -> Bool {
        url.scheme == "https" && url.host == apiBase.host
    }

    func resolve(_ url: URL) async throws -> ResolvedLink {
        let data = try await apiData(Self.apiBase.appendingPathComponent("resolve"), query: [("url", url.absoluteString)])
        let kind = try SCJSON.decode(SCKind.self, from: data).kind ?? ""
        switch kind {
        case "track":
            return .track(try SCJSON.decode(SCTrack.self, from: data))
        case "playlist", "system-playlist":
            return .playlist(try SCJSON.decode(SCPlaylist.self, from: data))
        default:
            return .unsupported(kind: kind)
        }
    }

    /// The playlist's tracks in order. SoundCloud embeds full details for only the first few;
    /// the rest arrive as bare ids and are fetched here, 50 per request.
    func tracks(in playlist: SCPlaylist) async throws -> [PlaylistEntry] {
        let listed = playlist.tracks ?? []
        let missingIDs = listed.filter { $0.media == nil }.map { $0.id }
        var fetched: [Int: SCTrack] = [:]
        for chunk in missingIDs.chunked(into: 50) {
            var query = [("ids", chunk.map { String($0) }.joined(separator: ","))]
            if let token = playlist.secretToken, let playlistID = playlist.id {
                query.append(("playlistId", String(playlistID)))
                query.append(("playlistSecretToken", token))
            }
            let data = try await apiData(Self.apiBase.appendingPathComponent("tracks"), query: query)
            for track in try SCJSON.decode([SCTrack].self, from: data) {
                fetched[track.id] = track
            }
        }
        return listed.map { listedTrack in
            PlaylistEntry(id: listedTrack.id, track: listedTrack.media != nil ? listedTrack : fetched[listedTrack.id])
        }
    }

    /// Exchanges a stream's API address for the real, signed media URL (valid for a short while).
    func streamURL(for candidate: StreamCandidate) async throws -> URL {
        let data = try await apiData(candidate.apiURL)
        guard let location = try SCJSON.decode(SCStreamLocation.self, from: data).url, let url = URL(string: location) else {
            throw SCError.badResponse("SoundCloud didn't return a stream address.")
        }
        return url
    }

    /// on.soundcloud.com share links redirect to the real track or playlist page.
    func expandShortLink(_ url: URL) async throws -> URL {
        let (_, response) = try await session.data(from: url)
        guard
            let finalURL = response.url,
            let expanded = LinkParser.normalize(finalURL.absoluteString),
            !LinkParser.isShortLink(expanded)
        else {
            throw SCError.unsupportedLink("Couldn't open this short link. Paste the full soundcloud.com link instead.")
        }
        return expanded
    }

    // MARK: - API plumbing

    private func apiData(_ url: URL, query: [(String, String)] = []) async throws -> Data {
        var id = try await currentClientID()
        var token: String?
        if let account = account, Self.sendsSignIn(to: url) {
            token = try await account.accessToken(clientID: id)
        }
        var refreshedClientID = false
        var rejectedToken = false
        var rateLimitWaits = 0
        while true {
            var request = URLRequest(url: Net.appendingQuery([("client_id", id)] + query, to: url))
            request.timeoutInterval = session.configuration.timeoutIntervalForRequest
            if let token = token {
                request.setValue("OAuth \(token)", forHTTPHeaderField: "Authorization")
            }
            let (data, response) = try await session.data(for: request)
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            if (200..<300).contains(status) {
                return data
            }
            // SoundCloud rotates the web client id now and then; a stale one gets 401/403.
            if status == 401 || status == 403, !refreshedClientID {
                refreshedClientID = true
                id = try await refreshClientID(replacing: id)
                continue
            }
            // Still refused with a fresh client id: the sign-in expired or was revoked. Renew it if possible,
            // otherwise carry on signed out (free streams) rather than failing the track.
            if status == 401, let rejected = token, !rejectedToken, let account = account {
                rejectedToken = true
                token = try await account.rejected(rejected, clientID: id)
                continue
            }
            // The API allows roughly 600 requests per 10 minutes; back off and try again.
            if status == 429, rateLimitWaits < 3 {
                rateLimitWaits += 1
                try await Task.sleep(nanoseconds: UInt64(20 * rateLimitWaits) * 1_000_000_000)
                continue
            }
            throw SCError.http(status)
        }
    }

    private func currentClientID() async throws -> String {
        if let id = clientID {
            return id
        }
        return try await refreshClientID(replacing: nil)
    }

    /// Fetches a fresh client id, unless another request already replaced the stale one.
    /// Concurrent callers share a single fetch.
    private func refreshClientID(replacing staleID: String?) async throws -> String {
        if let id = clientID, id != staleID {
            return id
        }
        if let running = clientIDTask {
            return try await running.value
        }
        let session = self.session
        let task = Task<String, Error> {
            try await ClientIDScraper.fetch(session: session)
        }
        clientIDTask = task
        defer { clientIDTask = nil }
        let id = try await task.value
        clientID = id
        UserDefaults.standard.set(id, forKey: Self.clientIDDefaultsKey)
        return id
    }
}

/// Finds the public client id that soundcloud.com's web player sends with every API request. It
/// lives in one of the site's JavaScript bundles; the newest bundles are listed last.
enum ClientIDScraper {
    static func fetch(session: URLSession) async throws -> String {
        let home = try await Net.text(from: URL(string: "https://soundcloud.com/")!, session: session)
        for script in scriptURLs(in: home).reversed() {
            guard let javascript = try? await Net.text(from: script, session: session) else { continue }
            if let id = clientID(in: javascript) {
                return id
            }
        }
        throw SCError.clientIDNotFound
    }

    /// Script URLs on SoundCloud's own asset host (third-party scripts are skipped).
    static func scriptURLs(in html: String) -> [URL] {
        TextMatch.captures(of: #"<script[^>]+src="([^"]+)""#, in: html)
            .compactMap { URL(string: $0) }
            .filter { $0.scheme == "https" && ($0.host ?? "").hasSuffix("sndcdn.com") }
    }

    static func clientID(in javascript: String) -> String? {
        TextMatch.firstCapture(of: #"client_id\s*:\s*"([0-9a-zA-Z]{32})""#, in: javascript)
            ?? TextMatch.firstCapture(of: #"client_id=([0-9a-zA-Z]{32})"#, in: javascript)
    }
}

extension Array {
    func chunked(into size: Int) -> [[Element]] {
        stride(from: 0, to: count, by: size).map { Array(self[$0..<Swift.min($0 + size, count)]) }
    }
}
