import Foundation

struct HLSMediaPlaylist: Equatable {
    /// fMP4 streams (SoundCloud's AAC) start with an initialization segment (EXT-X-MAP).
    var initSegment: URL?
    var segments: [URL] = []
    var isEncrypted = false
}

/// Just enough of HLS (RFC 8216) for SoundCloud's audio streams: VOD media playlists, plus picking
/// the highest-bandwidth variant if a master playlist shows up.
enum HLSParser {
    static func isMasterPlaylist(_ text: String) -> Bool {
        text.contains("#EXT-X-STREAM-INF")
    }

    static func bestVariant(in text: String, baseURL: URL) -> URL? {
        var best: (bandwidth: Int, url: URL)?
        var pendingBandwidth: Int?
        for line in lines(of: text) {
            if line.hasPrefix("#EXT-X-STREAM-INF") {
                pendingBandwidth = attribute("BANDWIDTH", in: line).flatMap { Int($0) } ?? 0
            } else if !line.hasPrefix("#"), let bandwidth = pendingBandwidth {
                pendingBandwidth = nil
                if let url = URL(string: line, relativeTo: baseURL)?.absoluteURL, bandwidth > (best?.bandwidth ?? -1) {
                    best = (bandwidth, url)
                }
            }
        }
        return best?.url
    }

    static func parseMedia(_ text: String, baseURL: URL) -> HLSMediaPlaylist {
        var playlist = HLSMediaPlaylist()
        for line in lines(of: text) {
            if line.hasPrefix("#EXT-X-MAP:") {
                if let uri = attribute("URI", in: line) {
                    playlist.initSegment = URL(string: uri, relativeTo: baseURL)?.absoluteURL
                }
            } else if line.hasPrefix("#EXT-X-KEY:") {
                let method = attribute("METHOD", in: line) ?? "NONE"
                if method.uppercased() != "NONE" {
                    playlist.isEncrypted = true
                }
            } else if !line.hasPrefix("#") {
                if let url = URL(string: line, relativeTo: baseURL)?.absoluteURL {
                    playlist.segments.append(url)
                }
            }
        }
        return playlist
    }

    /// Value of an attribute in a tag line such as `#EXT-X-MAP:URI="init.mp4",BYTERANGE="..."`.
    static func attribute(_ name: String, in line: String) -> String? {
        let pattern = "(?:^|[:,])" + NSRegularExpression.escapedPattern(for: name) + "=(\"[^\"]*\"|[^,]*)"
        guard let raw = TextMatch.firstCapture(of: pattern, in: line) else { return nil }
        return raw.trimmingCharacters(in: CharacterSet(charactersIn: "\""))
    }

    private static func lines(of text: String) -> [String] {
        text.components(separatedBy: .newlines)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
    }
}

enum HLSDownloader {
    /// Downloads every segment of the stream, in order, into one file. Concatenation is all it
    /// takes: MP3 segments are plain MPEG frames, and init segment + fMP4 fragments form a valid
    /// fragmented MP4.
    static func download(
        playlistURL: URL,
        to destination: URL,
        session: URLSession = Net.session,
        progress: @escaping (Double) -> Void
    ) async throws -> HLSMediaPlaylist {
        var text = try await Net.text(from: playlistURL, session: session)
        var baseURL = playlistURL
        if HLSParser.isMasterPlaylist(text) {
            guard let variant = HLSParser.bestVariant(in: text, baseURL: playlistURL) else {
                throw SCError.badResponse("The stream playlist is empty.")
            }
            text = try await Net.text(from: variant, session: session)
            baseURL = variant
        }

        let playlist = HLSParser.parseMedia(text, baseURL: baseURL)
        if playlist.isEncrypted {
            throw SCError.noStream("This stream is encrypted and can't be saved.")
        }
        if playlist.segments.isEmpty {
            throw SCError.badResponse("The stream has no audio segments.")
        }

        guard FileManager.default.createFile(atPath: destination.path, contents: nil) else {
            throw CocoaError(.fileWriteUnknown, userInfo: [NSFilePathErrorKey: destination.path])
        }
        let handle = try FileHandle(forWritingTo: destination)
        defer { try? handle.close() }

        if let initSegment = playlist.initSegment {
            let data = try await Net.dataWithRetry(from: initSegment, session: session)
            try handle.write(contentsOf: data)
        }
        for (index, segment) in playlist.segments.enumerated() {
            try Task.checkCancellation()
            let data = try await Net.dataWithRetry(from: segment, session: session)
            try handle.write(contentsOf: data)
            progress(Double(index + 1) / Double(playlist.segments.count))
        }
        return playlist
    }
}
