import AVFoundation
import XCTest
@testable import SoundCloudDownloader

final class AIFFWriterTests: XCTestCase {
    func testStoresSampleRatesAs80BitExtendedFloats() {
        XCTAssertEqual([UInt8](AIFFWriter.extended80(44100)), [0x40, 0x0E, 0xAC, 0x44, 0, 0, 0, 0, 0, 0])
        XCTAssertEqual([UInt8](AIFFWriter.extended80(48000)), [0x40, 0x0E, 0xBB, 0x80, 0, 0, 0, 0, 0, 0])
    }

    func testConvertsHLSFragmentsToATaggedAIFF() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("song.aiff")
        let metadata = TrackMetadata(title: "Test Title", artist: "Test Artist", album: "Test Album", artwork: try Fixtures.jpeg())

        try await AIFFWriter.convert(audio: try Fixtures.url("hls-fmp4-sample", "mp4"), to: destination, metadata: metadata)

        let data = try Data(contentsOf: destination)
        XCTAssertEqual(String(decoding: data.prefix(4), as: UTF8.self), "FORM")
        XCTAssertEqual(String(decoding: data[8..<12], as: UTF8.self), "AIFF")
        let formSize = data[4..<8].reduce(0) { $0 << 8 | Int($1) }
        XCTAssertEqual(formSize, data.count - 8)

        let asset = AVURLAsset(url: destination)
        let duration = try await asset.load(.duration)
        XCTAssertEqual(duration.seconds, 2.0, accuracy: 0.1)

        let tracks = try await asset.loadTracks(withMediaType: .audio)
        let track = try XCTUnwrap(tracks.first)
        let formats = try await track.load(.formatDescriptions)
        let description = try XCTUnwrap(formats.first.flatMap { CMAudioFormatDescriptionGetStreamBasicDescription($0)?.pointee })
        XCTAssertEqual(description.mFormatID, kAudioFormatLinearPCM)
        XCTAssertEqual(description.mBitsPerChannel, 16)
        XCTAssertEqual(description.mChannelsPerFrame, 2)
        XCTAssertEqual(description.mSampleRate, 44100)

        let items = try await asset.load(.commonMetadata)
        let title = try await metadataString(.commonIdentifierTitle, in: items)
        let artist = try await metadataString(.commonIdentifierArtist, in: items)
        XCTAssertEqual(title, "Test Title")
        XCTAssertEqual(artist, "Test Artist")
        XCTAssertFalse(AVMetadataItem.metadataItems(from: items, filteredByIdentifier: .commonIdentifierArtwork).isEmpty)
    }

    func testConvertsMP3ToAIFF() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("song.aiff")
        // Three text frames and no picture make an odd-length ID3 tag, which needs a pad byte.
        let metadata = TrackMetadata(title: "Odd", artist: "A", album: "B", artwork: nil)
        XCTAssertEqual(ID3Writer.tag(for: metadata).count % 2, 1)

        try await AIFFWriter.convert(audio: try Fixtures.url("sine-untagged", "mp3"), to: destination, metadata: metadata)

        let data = try Data(contentsOf: destination)
        XCTAssertEqual(data.count % 2, 0)
        XCTAssertEqual(data[4..<8].reduce(0) { $0 << 8 | Int($1) }, data.count - 8)
        let duration = try await AVURLAsset(url: destination).load(.duration)
        XCTAssertEqual(duration.seconds, 1.0, accuracy: 0.15)
    }
}
