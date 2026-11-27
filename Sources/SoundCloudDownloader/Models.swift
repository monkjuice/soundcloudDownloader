import Foundation

// JSON shapes returned by api-v2.soundcloud.com, the anonymous API that soundcloud.com's own web
// player uses. Everything is optional because SoundCloud omits fields freely (playlist entries
// beyond the first few are stubs that carry only an id).

struct SCUser: Decodable {
    let id: Int?
    let username: String?
    let avatarUrl: String?
}

struct SCPublisherMetadata: Decodable {
    let artist: String?
}

struct SCTranscodingFormat: Decodable {
    let streamProtocol: String?
    let mimeType: String?

    enum CodingKeys: String, CodingKey {
        case streamProtocol = "protocol"
        case mimeType
    }
}

struct SCTranscoding: Decodable {
    let url: String?
    let preset: String?
    let snipped: Bool?
    let quality: String?
    let format: SCTranscodingFormat?
}

struct SCMedia: Decodable {
    let transcodings: [SCTranscoding]?
}

struct SCTrack: Decodable {
    let id: Int
    let title: String?
    let permalinkUrl: String?
    let artworkUrl: String?
    let duration: Int?
    let policy: String?
    let user: SCUser?
    let publisherMetadata: SCPublisherMetadata?
    let media: SCMedia?
    /// The track's "Buy" / "Free download" link (Bandcamp, Beatport, Hypeddit, …), if the uploader set one.
    let purchaseUrl: String?
    let purchaseTitle: String?
}

extension SCTrack {
    var displayTitle: String {
        nonEmpty(title) ?? "Track \(id)"
    }

    var displayArtist: String {
        nonEmpty(publisherMetadata?.artist) ?? nonEmpty(user?.username) ?? "Unknown Artist"
    }

    /// Only http(s) links; the value comes from the uploader.
    var purchasePageURL: URL? {
        guard let raw = nonEmpty(purchaseUrl), let url = URL(string: raw), url.scheme == "https" || url.scheme == "http" else {
            return nil
        }
        return url
    }

    /// Artwork (or the uploader's avatar) at one of SoundCloud's fixed sizes, e.g. "t500x500".
    /// SoundCloud's URLs end in "-large.jpg" (100 px); the size is just a different suffix.
    func artworkURL(size: String) -> URL? {
        guard let raw = nonEmpty(artworkUrl) ?? nonEmpty(user?.avatarUrl) else { return nil }
        return URL(string: raw.replacingOccurrences(of: "-large.", with: "-\(size)."))
    }
}

struct SCPlaylist: Decodable {
    /// Numeric for user playlists and albums; SoundCloud's own "system" playlists use string ids.
    let id: Int?
    let title: String?
    let secretToken: String?
    let tracks: [SCTrack]?

    enum CodingKeys: String, CodingKey {
        case id, title, secretToken, tracks
    }

    init(from decoder: Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        id = try? container.decode(Int.self, forKey: .id)
        title = try container.decodeIfPresent(String.self, forKey: .title)
        secretToken = try container.decodeIfPresent(String.self, forKey: .secretToken)
        tracks = try container.decodeIfPresent([SCTrack].self, forKey: .tracks)
    }
}

struct SCKind: Decodable {
    let kind: String?
}

struct SCStreamLocation: Decodable {
    let url: String?
}

enum SCJSON {
    static func decode<T: Decodable>(_ type: T.Type, from data: Data) throws -> T {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        do {
            return try decoder.decode(type, from: data)
        } catch {
            throw SCError.badResponse("SoundCloud sent a reply this app doesn't understand.")
        }
    }
}

enum SCError: LocalizedError, Equatable {
    case http(Int)
    case clientIDNotFound
    case badResponse(String)
    case noStream(String)
    case unsupportedLink(String)

    var errorDescription: String? {
        switch self {
        case .http(401), .http(403):
            return "SoundCloud refused access — the track may be private or blocked in your country."
        case .http(404):
            return "Not found — the link may be wrong, or the track was deleted or made private."
        case .http(429):
            return "SoundCloud is limiting requests. Wait a few minutes, then click Retry Failed."
        case .http(let status):
            return "SoundCloud returned an error (HTTP \(status))."
        case .clientIDNotFound:
            return "Couldn't connect to SoundCloud. Check your internet connection and try again."
        case .badResponse(let message), .noStream(let message), .unsupportedLink(let message):
            return message
        }
    }
}

func nonEmpty(_ value: String?) -> String? {
    guard let trimmed = value?.trimmingCharacters(in: .whitespacesAndNewlines), !trimmed.isEmpty else {
        return nil
    }
    return trimmed
}
