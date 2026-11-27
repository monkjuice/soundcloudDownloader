import AVFoundation
import Foundation

struct TrackMetadata {
    var title: String
    var artist: String
    var album: String?
    var artwork: Data?
}

enum TaggingError: LocalizedError {
    case exportUnavailable
    case exportFailed
    case noAudio
    case tooLong

    var errorDescription: String? {
        switch self {
        case .exportUnavailable: return "macOS can't rewrite this audio file."
        case .exportFailed: return "macOS couldn't finish writing the audio file."
        case .noAudio: return "The download contains no audio macOS can read."
        case .tooLong: return "The track is too long for an AIFF file (over 4 GB)."
        }
    }
}

/// Writes an ID3v2.3 tag (title, artist, album, cover) in front of MP3 audio. v2.3 rather than
/// v2.4 because it is what Finder, Music and most players read most reliably.
enum ID3Writer {
    static func write(audio source: URL, to destination: URL, metadata: TrackMetadata) throws {
        let audio = try Data(contentsOf: source, options: .mappedIfSafe)
        let start = audioStart(in: audio)
        guard FileManager.default.createFile(atPath: destination.path, contents: tag(for: metadata)) else {
            throw CocoaError(.fileWriteUnknown, userInfo: [NSFilePathErrorKey: destination.path])
        }
        let handle = try FileHandle(forWritingTo: destination)
        defer { try? handle.close() }
        _ = try handle.seekToEnd()
        try handle.write(contentsOf: audio[(audio.startIndex + start)...])
    }

    static func tag(for metadata: TrackMetadata) -> Data {
        var frames = Data()
        frames.append(textFrame("TIT2", metadata.title))
        frames.append(textFrame("TPE1", metadata.artist))
        if let album = metadata.album {
            frames.append(textFrame("TALB", album))
        }
        if let artwork = metadata.artwork {
            frames.append(pictureFrame(artwork))
        }
        var header = Data("ID3".utf8)
        header.append(contentsOf: [3, 0, 0]) // version 2.3.0, no flags
        header.append(synchsafe(frames.count))
        return header + frames
    }

    /// Offset of the first audio byte, skipping an ID3v2 tag the file may already carry.
    static func audioStart(in data: Data) -> Int {
        let bytes = [UInt8](data.prefix(10))
        guard bytes.count == 10, bytes[0] == 0x49, bytes[1] == 0x44, bytes[2] == 0x33 else { return 0 }
        let b6 = Int(bytes[6] & 0x7F), b7 = Int(bytes[7] & 0x7F), b8 = Int(bytes[8] & 0x7F), b9 = Int(bytes[9] & 0x7F)
        let size = (b6 << 21) | (b7 << 14) | (b8 << 7) | b9
        let footer = (bytes[5] & 0x10) != 0 ? 10 : 0
        return min(10 + size + footer, data.count)
    }

    static func synchsafe(_ value: Int) -> Data {
        Data([UInt8((value >> 21) & 0x7F), UInt8((value >> 14) & 0x7F), UInt8((value >> 7) & 0x7F), UInt8(value & 0x7F)])
    }

    private static func textFrame(_ id: String, _ text: String) -> Data {
        var body = Data([0x01, 0xFF, 0xFE]) // UTF-16 with a little-endian byte order mark
        body.append(text.data(using: .utf16LittleEndian) ?? Data())
        body.append(contentsOf: [0, 0])
        return frame(id, body)
    }

    private static func pictureFrame(_ image: Data) -> Data {
        var body = Data([0x00]) // ISO-8859-1 description
        body.append(Data(ImageKind.mimeType(of: image).utf8))
        body.append(contentsOf: [0x00, 0x03, 0x00]) // end of MIME type, "front cover", empty description
        body.append(image)
        return frame("APIC", body)
    }

    private static func frame(_ id: String, _ body: Data) -> Data {
        var frame = Data(id.utf8)
        let size = body.count
        frame.append(contentsOf: [UInt8((size >> 24) & 0xFF), UInt8((size >> 16) & 0xFF), UInt8((size >> 8) & 0xFF), UInt8(size & 0xFF)])
        frame.append(contentsOf: [0, 0]) // frame flags
        frame.append(body)
        return frame
    }
}

/// Rewrites AAC audio into a regular .m4a with iTunes-style tags. SoundCloud's AAC arrives as
/// HLS fragments (a fragmented MP4); a passthrough export turns that into an ordinary file that
/// Music, Finder and every player handle, without re-encoding.
enum M4AWriter {
    static func export(audio source: URL, to destination: URL, metadata: TrackMetadata) async throws {
        let asset = AVURLAsset(url: source)
        guard let session = AVAssetExportSession(asset: asset, presetName: AVAssetExportPresetPassthrough) else {
            throw TaggingError.exportUnavailable
        }
        session.outputURL = destination
        session.outputFileType = .m4a
        session.metadata = metadataItems(for: metadata)
        await withCheckedContinuation { (continuation: CheckedContinuation<Void, Never>) in
            session.exportAsynchronously {
                continuation.resume()
            }
        }
        if session.status != .completed {
            throw session.error ?? TaggingError.exportFailed
        }
    }

    static func metadataItems(for metadata: TrackMetadata) -> [AVMetadataItem] {
        var items = [
            item(.iTunesMetadataSongName, metadata.title as NSString),
            item(.iTunesMetadataArtist, metadata.artist as NSString),
        ]
        if let album = metadata.album {
            items.append(item(.iTunesMetadataAlbum, album as NSString))
        }
        if let artwork = metadata.artwork {
            let dataType = ImageKind.isPNG(artwork) ? kCMMetadataBaseDataType_PNG : kCMMetadataBaseDataType_JPEG
            items.append(item(.iTunesMetadataCoverArt, artwork as NSData, dataType: dataType as String))
        }
        return items
    }

    private static func item(_ identifier: AVMetadataIdentifier, _ value: NSCopying & NSObjectProtocol, dataType: String? = nil) -> AVMetadataItem {
        let item = AVMutableMetadataItem()
        item.identifier = identifier
        item.value = value
        if let dataType = dataType {
            item.dataType = dataType
        }
        return item
    }
}

enum ImageKind {
    static func isPNG(_ data: Data) -> Bool {
        data.starts(with: [0x89, 0x50, 0x4E, 0x47])
    }

    static func mimeType(of data: Data) -> String {
        isPNG(data) ? "image/png" : "image/jpeg"
    }
}
