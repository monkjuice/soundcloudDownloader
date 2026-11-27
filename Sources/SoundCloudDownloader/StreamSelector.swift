import Foundation

enum AudioCodec: Equatable {
    case aac, mp3, opus

    var displayName: String {
        switch self {
        case .aac: return "AAC"
        case .mp3: return "MP3"
        case .opus: return "Opus"
        }
    }

    var fileExtension: String {
        switch self {
        case .aac: return "m4a"
        case .mp3: return "mp3"
        case .opus: return "opus"
        }
    }

    /// Rough perceptual quality per kbps, relative to MP3. Opus is ranked by quality here but still
    /// loses to AAC/MP3 at the bitrates SoundCloud serves (64 kbps), which also suits a Mac: Apple's
    /// apps don't play .opus files.
    var qualityWeight: Int {
        switch self {
        case .aac: return 125
        case .mp3: return 100
        case .opus: return 150
        }
    }
}

/// One stream SoundCloud offers for a track ("transcoding" in its API).
struct StreamCandidate: Equatable {
    /// API address that, given a client_id, answers with the actual (signed, short-lived) stream URL.
    let apiURL: URL
    let codec: AudioCodec
    let kbps: Int
    let isHLS: Bool

    var label: String {
        "\(codec.displayName) \(kbps) kbps"
    }
}

/// Picks the best stream: highest quality first, a single-file (progressive) download before HLS
/// when the quality is equal. Skips 30-second previews, DRM-encrypted streams and the "abr" adaptive
/// playlists (yt-dlp treats those as broken too).
enum StreamSelector {
    static func candidates(for track: SCTrack) -> [StreamCandidate] {
        let all = (track.media?.transcodings ?? []).compactMap(candidate(from:))
        return all.sorted { score($0) > score($1) }
    }

    static func candidate(from transcoding: SCTranscoding) -> StreamCandidate? {
        guard let urlString = transcoding.url, let url = URL(string: urlString), let preset = transcoding.preset else {
            return nil
        }
        if preset.lowercased().hasPrefix("abr") { return nil }
        if transcoding.snipped == true || urlString.contains("/preview/") { return nil }
        let streamProtocol = transcoding.format?.streamProtocol ?? "progressive"
        if isEncrypted(protocol: streamProtocol, url: urlString) { return nil }
        guard let codec = codec(mimeType: transcoding.format?.mimeType, preset: preset) else { return nil }
        let isHLS = streamProtocol == "hls" || urlString.contains("/hls")
        return StreamCandidate(
            apiURL: url,
            codec: codec,
            kbps: kbps(preset: preset, codec: codec, quality: transcoding.quality),
            isHLS: isHLS
        )
    }

    /// Why a track has no usable stream, phrased for the person using the app.
    static func unavailableReason(for track: SCTrack) -> String {
        if track.policy == "BLOCK" {
            return "This track isn't available in your country."
        }
        let transcodings = track.media?.transcodings ?? []
        if transcodings.isEmpty {
            return "SoundCloud offers no stream for this track."
        }
        if transcodings.contains(where: { $0.snipped == true }) {
            return "Only a 30-second preview is available (SoundCloud Go+ track)."
        }
        if transcodings.contains(where: { isEncrypted(protocol: $0.format?.streamProtocol ?? "", url: $0.url ?? "") }) {
            return "This track is DRM-protected and can't be saved."
        }
        return "No downloadable stream found for this track."
    }

    static func isEncrypted(protocol streamProtocol: String, url: String) -> Bool {
        streamProtocol.hasPrefix("ctr-")
            || streamProtocol.hasPrefix("cbc-")
            || streamProtocol == "encrypted-hls"
            || url.contains("/encrypted-hls")
    }

    static func codec(mimeType: String?, preset: String) -> AudioCodec? {
        let mime = (mimeType ?? "").lowercased()
        if mime.contains("mp4a") || mime.contains("audio/mp4") || mime.contains("aac") { return .aac }
        if mime.contains("opus") || mime.contains("ogg") { return .opus }
        if mime.contains("audio/mpeg") && !mime.contains("mpegurl") { return .mp3 }
        let name = preset.lowercased()
        if name.hasPrefix("aac") { return .aac }
        if name.hasPrefix("mp3") { return .mp3 }
        if name.hasPrefix("opus") { return .opus }
        return nil
    }

    /// Presets such as "aac_160k" carry their bitrate; older ones ("mp3_0_0", "opus_0_0") have
    /// fixed, well-known bitrates.
    static func kbps(preset: String, codec: AudioCodec, quality: String?) -> Int {
        if let digits = TextMatch.firstCapture(of: #"(\d+)k$"#, in: preset), let value = Int(digits) {
            return value
        }
        switch codec {
        case .aac: return quality == "hq" ? 256 : 128
        case .mp3: return 128
        case .opus: return 64
        }
    }

    static func score(_ candidate: StreamCandidate) -> Int {
        candidate.kbps * candidate.codec.qualityWeight * 10 + (candidate.isHLS ? 0 : 1)
    }
}
