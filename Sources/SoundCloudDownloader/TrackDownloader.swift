import Foundation

enum DownloadProgress {
    case preparing
    case downloading(fraction: Double, format: String)
    case finishing
}

enum OutputFormat: String, CaseIterable, Identifiable {
    /// Uncompressed AIFF: plays in rekordbox and on every CDJ, keeps tags and artwork.
    case aiff
    /// The stream exactly as SoundCloud serves it (.m4a or .mp3), only tagged.
    case original

    var id: String { rawValue }

    var title: String {
        switch self {
        case .aiff: return "AIFF (rekordbox, CDJs)"
        case .original: return "As streamed (.m4a / .mp3)"
        }
    }

    /// A file with one of these extensions counts as "already downloaded" in this format.
    /// Opus can't be converted to AIFF, so an .opus file is the final result in both formats.
    var existingFileExtensions: [String] {
        switch self {
        case .aiff: return ["aiff", "aif", "opus"]
        case .original: return ["m4a", "mp3", "opus", "aac", "ts"]
        }
    }
}

enum DownloadOutcome {
    case saved(URL, format: String)
    case alreadyInFolder(URL)
}

/// Downloads one track in the best quality SoundCloud streams it in, tags it, and moves it into
/// the destination folder. Partial files never land in the destination: everything is assembled
/// in a temporary folder on the same volume first.
struct TrackDownloader {
    let client: SoundCloudClient
    var session: URLSession = Net.session

    func download(
        track: SCTrack,
        into directory: URL,
        album: String?,
        format outputFormat: OutputFormat,
        progress: @escaping (DownloadProgress) -> Void
    ) async throws -> DownloadOutcome {
        let baseName = FileNaming.baseName(artist: track.displayArtist, title: track.displayTitle)
        if let existing = FileNaming.existingAudioFile(baseName: baseName, extensions: outputFormat.existingFileExtensions, in: directory) {
            return .alreadyInFolder(existing)
        }

        let candidates = StreamSelector.candidates(for: track)
        guard !candidates.isEmpty else {
            throw SCError.noStream(StreamSelector.unavailableReason(for: track))
        }

        // If the best stream fails for some reason, the next best is still better than nothing.
        var lastError: Error = SCError.noStream(StreamSelector.unavailableReason(for: track))
        for candidate in candidates {
            do {
                return try await download(track, using: candidate, baseName: baseName, into: directory, album: album, format: outputFormat, progress: progress)
            } catch {
                if Net.isCancellation(error) { throw error }
                lastError = error
            }
        }
        throw lastError
    }

    private func download(
        _ track: SCTrack,
        using candidate: StreamCandidate,
        baseName: String,
        into directory: URL,
        album: String?,
        format outputFormat: OutputFormat,
        progress: @escaping (DownloadProgress) -> Void
    ) async throws -> DownloadOutcome {
        progress(.preparing)
        let streamURL = try await client.streamURL(for: candidate)

        let fileManager = FileManager.default
        let workFolder = try makeWorkFolder(near: directory)
        defer { try? fileManager.removeItem(at: workFolder) }

        let format = candidate.label
        progress(.downloading(fraction: 0, format: format))
        let rawFile: URL
        if candidate.isHLS {
            let partial = workFolder.appendingPathComponent("stream.download")
            let playlist = try await HLSDownloader.download(playlistURL: streamURL, to: partial, session: session) { fraction in
                progress(.downloading(fraction: fraction, format: format))
            }
            rawFile = workFolder.appendingPathComponent("stream.\(rawExtension(of: playlist, codec: candidate.codec))")
            try fileManager.moveItem(at: partial, to: rawFile)
        } else {
            rawFile = workFolder.appendingPathComponent("stream.\(candidate.codec.fileExtension)")
            try await Net.download(from: streamURL, to: rawFile, session: session) { fraction in
                progress(.downloading(fraction: fraction, format: format))
            }
        }

        progress(.finishing)
        let artworkData = await artwork(for: track)
        let metadata = TrackMetadata(title: track.displayTitle, artist: track.displayArtist, album: album, artwork: artworkData)

        let finished: (file: URL, note: String?)
        if outputFormat == .aiff {
            let aiffFile = workFolder.appendingPathComponent("\(baseName).aiff")
            do {
                let reduction = try await AIFFWriter.convert(audio: rawFile, to: aiffFile, metadata: metadata)
                // Say so when peaks had to be limited to fit 16 bits.
                finished = (aiffFile, reduction < -0.05 ? "→ AIFF, peaks limited by \(String(format: "%.1f", -reduction)) dB" : "→ AIFF")
            } catch {
                if Net.isCancellation(error) { throw error }
                // Keep the audio in its streamed format rather than losing the download.
                try? fileManager.removeItem(at: aiffFile)
                let kept = try await saveAsStreamed(rawFile, codec: candidate.codec, baseName: baseName, in: workFolder, metadata: metadata)
                finished = (kept.file, "(AIFF failed: \(error.localizedDescription))")
            }
        } else {
            finished = try await saveAsStreamed(rawFile, codec: candidate.codec, baseName: baseName, in: workFolder, metadata: metadata)
        }

        let destination = FileNaming.availableURL(for: directory.appendingPathComponent(finished.file.lastPathComponent))
        try fileManager.moveItem(at: finished.file, to: destination)
        let label = [format, finished.note].compactMap { $0 }.joined(separator: " ")
        return .saved(destination, format: label)
    }

    /// Tags the stream in its own format: ID3 for MP3, a remux into a regular .m4a for AAC.
    private func saveAsStreamed(
        _ rawFile: URL,
        codec: AudioCodec,
        baseName: String,
        in workFolder: URL,
        metadata: TrackMetadata
    ) async throws -> (file: URL, note: String?) {
        let fileManager = FileManager.default
        let file = workFolder.appendingPathComponent("\(baseName).\(codec.fileExtension)")
        switch codec {
        case .mp3:
            try ID3Writer.write(audio: rawFile, to: file, metadata: metadata)
            return (file, nil)
        case .aac:
            do {
                try await M4AWriter.export(audio: rawFile, to: file, metadata: metadata)
                return (file, nil)
            } catch {
                // Keep the audio even if macOS can't remux it; it is still playable, just untagged.
                try? fileManager.removeItem(at: file)
                let ext = ["mp4", "m4a"].contains(rawFile.pathExtension) ? "m4a" : rawFile.pathExtension
                let untagged = workFolder.appendingPathComponent("\(baseName).\(ext)")
                try fileManager.moveItem(at: rawFile, to: untagged)
                return (untagged, "(untagged)")
            }
        case .opus:
            try fileManager.moveItem(at: rawFile, to: file)
            return (file, nil)
        }
    }

    /// fMP4 streams have an init segment; other streams keep their segments' own extension
    /// (".mp3", ".opus", ".aac"), which tells AVFoundation how to read the file.
    private func rawExtension(of playlist: HLSMediaPlaylist, codec: AudioCodec) -> String {
        if playlist.initSegment != nil {
            return "mp4"
        }
        let segmentExtension = playlist.segments.first?.pathExtension.lowercased() ?? ""
        return segmentExtension.isEmpty ? codec.fileExtension : segmentExtension
    }

    private func artwork(for track: SCTrack) async -> Data? {
        guard let url = track.artworkURL(size: "t500x500") else { return nil }
        return try? await Net.data(from: url, session: session)
    }

    /// A scratch folder on the destination's volume, so the final move is instant and atomic.
    private func makeWorkFolder(near directory: URL) throws -> URL {
        let fileManager = FileManager.default
        if let folder = try? fileManager.url(for: .itemReplacementDirectory, in: .userDomainMask, appropriateFor: directory, create: true) {
            return folder
        }
        let folder = fileManager.temporaryDirectory.appendingPathComponent("SoundCloudDownloader-\(UUID().uuidString)", isDirectory: true)
        try fileManager.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }
}
