import AVFoundation
import XCTest
@testable import SoundCloudDownloader

final class ID3WriterTests: XCTestCase {
    func testTagHasAnID3v23HeaderWithTheRightSize() {
        let tag = ID3Writer.tag(for: TrackMetadata(title: "Tïtle ☂", artist: "Ärtist", album: nil, artwork: nil))
        XCTAssertEqual(Array(tag.prefix(5)), [0x49, 0x44, 0x33, 3, 0])
        // The synchsafe size in the header must cover exactly the frames that follow it.
        XCTAssertEqual(ID3Writer.audioStart(in: tag), tag.count)
    }

    func testReplacesAnExistingTagAndKeepsTheAudioIntact() throws {
        let folder = try makeTemporaryFolder(self)
        let audio = Data([0xFF, 0xFB, 0x90, 0x64, 1, 2, 3, 4])
        let source = folder.appendingPathComponent("old.mp3")
        try (ID3Writer.tag(for: TrackMetadata(title: "Old", artist: "Old", album: nil, artwork: nil)) + audio).write(to: source)

        let destination = folder.appendingPathComponent("new.mp3")
        try ID3Writer.write(audio: source, to: destination, metadata: TrackMetadata(title: "New", artist: "Someone", album: "Set", artwork: nil))

        let result = try Data(contentsOf: destination)
        XCTAssertEqual(result.suffix(from: ID3Writer.audioStart(in: result)), audio)
        XCTAssertNil(result.range(of: "Old".data(using: .utf16LittleEndian)!))
    }

    func testMacOSReadsTheWrittenTags() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("tagged.mp3")
        let metadata = TrackMetadata(title: "Test Title", artist: "Test Artist", album: "Test Album", artwork: try Fixtures.jpeg())
        try ID3Writer.write(audio: try Fixtures.url("sine-untagged", "mp3"), to: destination, metadata: metadata)

        let asset = AVURLAsset(url: destination)
        let items = try await asset.load(.commonMetadata)
        let title = try await metadataString(.commonIdentifierTitle, in: items)
        let artist = try await metadataString(.commonIdentifierArtist, in: items)
        let album = try await metadataString(.commonIdentifierAlbumName, in: items)
        XCTAssertEqual(title, "Test Title")
        XCTAssertEqual(artist, "Test Artist")
        XCTAssertEqual(album, "Test Album")
        XCTAssertFalse(AVMetadataItem.metadataItems(from: items, filteredByIdentifier: .commonIdentifierArtwork).isEmpty)

        let duration = try await asset.load(.duration)
        XCTAssertEqual(duration.seconds, 1.0, accuracy: 0.15)
    }
}

final class M4AWriterTests: XCTestCase {
    /// The fixture is what the app assembles from SoundCloud's AAC streams: an HLS init segment
    /// followed by its fMP4 fragments (2 s of a sine tone, made with ffmpeg).
    func testTurnsConcatenatedHLSFragmentsIntoATaggedM4A() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("song.m4a")
        let metadata = TrackMetadata(title: "Test Title", artist: "Test Artist", album: "Test Album", artwork: try Fixtures.jpeg())

        try await M4AWriter.export(audio: try Fixtures.url("hls-fmp4-sample", "mp4"), to: destination, metadata: metadata)

        let asset = AVURLAsset(url: destination)
        let duration = try await asset.load(.duration)
        XCTAssertEqual(duration.seconds, 2.0, accuracy: 0.1)

        let items = try await asset.load(.commonMetadata)
        let title = try await metadataString(.commonIdentifierTitle, in: items)
        let artist = try await metadataString(.commonIdentifierArtist, in: items)
        let album = try await metadataString(.commonIdentifierAlbumName, in: items)
        XCTAssertEqual(title, "Test Title")
        XCTAssertEqual(artist, "Test Artist")
        XCTAssertEqual(album, "Test Album")
        XCTAssertFalse(AVMetadataItem.metadataItems(from: items, filteredByIdentifier: .commonIdentifierArtwork).isEmpty)

        // A regular MP4 now, not a fragmented one.
        let data = try Data(contentsOf: destination)
        XCTAssertNil(data.range(of: Data("moof".utf8)))
    }
}
