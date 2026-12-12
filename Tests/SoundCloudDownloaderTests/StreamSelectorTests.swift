import XCTest
@testable import SoundCloudDownloader

/// The JSON mirrors what api-v2.soundcloud.com returned in November 2026.
final class StreamSelectorTests: XCTestCase {
    private func track(transcodings: String, policy: String = "ALLOW") throws -> SCTrack {
        let json = #"{"id": 1, "title": "Song", "policy": "\#(policy)", "media": {"transcodings": [\#(transcodings)]}}"#
        return try SCJSON.decode(SCTrack.self, from: Data(json.utf8))
    }

    private let aac160 = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/b/stream/hls", "preset": "aac_160k", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}"#
    private let aac96 = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/a/stream/hls", "preset": "aac_96k", "snipped": false, "quality": "lq", "format": {"protocol": "hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}"#
    private let abr = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/c/stream/hls", "preset": "abr_sq", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mpegurl"}}"#
    private let mp3HLS = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/d/stream/hls", "preset": "mp3_0_0", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mpeg"}}"#
    private let mp3Progressive = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/d/stream/progressive", "preset": "mp3_0_0", "snipped": false, "quality": "sq", "format": {"protocol": "progressive", "mime_type": "audio/mpeg"}}"#
    private let opus = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/e/stream/hls", "preset": "opus_0_0", "snipped": false, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/ogg; codecs=\"opus\""}}"#
    private let preview = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/f/preview/hls", "preset": "mp3_0_0", "snipped": true, "quality": "sq", "format": {"protocol": "hls", "mime_type": "audio/mpeg"}}"#
    private let drm = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/g/stream/ctr-encrypted-hls", "preset": "aac_160k", "snipped": false, "quality": "sq", "format": {"protocol": "ctr-encrypted-hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}"#

    func testPrefersAAC160AndSkipsTheAdaptivePlaylist() throws {
        let candidates = StreamSelector.candidates(for: try track(transcodings: [aac96, abr, aac160].joined(separator: ",")))
        XCTAssertEqual(candidates.map { $0.label }, ["AAC 160 kbps", "AAC 96 kbps"])
        XCTAssertEqual(candidates.first?.codec, .aac)
        XCTAssertEqual(candidates.first?.isHLS, true)
    }

    func testPrefersTheHQStreamASignedInAccountGets() throws {
        // What a signed-in SoundCloud Go account was offered in December 2026, in this order.
        let aac256 = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/h/stream/hls", "preset": "aac_256k", "snipped": false, "quality": "hq", "format": {"protocol": "hls", "mime_type": "audio/mp4; codecs=\"mp4a.40.2\""}}"#
        let abrHQ = #"{"url": "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/i/stream/hls", "preset": "abr_hq", "snipped": false, "quality": "hq", "format": {"protocol": "hls", "mime_type": "audio/mpegurl"}}"#
        let candidates = StreamSelector.candidates(for: try track(transcodings: [aac256, abrHQ, aac160, aac96, abr].joined(separator: ",")))
        XCTAssertEqual(candidates.map { $0.label }, ["AAC 256 kbps", "AAC 160 kbps", "AAC 96 kbps"])
    }

    func testPrefersTheSingleFileDownloadWhenQualityIsEqual() throws {
        let candidates = StreamSelector.candidates(for: try track(transcodings: [mp3HLS, mp3Progressive].joined(separator: ",")))
        XCTAssertEqual(candidates.count, 2)
        XCTAssertEqual(candidates.first?.isHLS, false)
        XCTAssertEqual(candidates.first?.label, "MP3 128 kbps")
    }

    func testRanksMP3AboveOpus() throws {
        let candidates = StreamSelector.candidates(for: try track(transcodings: [opus, mp3HLS].joined(separator: ",")))
        XCTAssertEqual(candidates.map { $0.codec }, [.mp3, .opus])
        XCTAssertEqual(candidates.last?.kbps, 64)
    }

    func testExplainsPreviewOnlyTracks() throws {
        let previewOnly = try track(transcodings: preview)
        XCTAssertTrue(StreamSelector.candidates(for: previewOnly).isEmpty)
        XCTAssertTrue(StreamSelector.unavailableReason(for: previewOnly).contains("30-second preview"))
    }

    func testExplainsDRMOnlyTracks() throws {
        let protected = try track(transcodings: drm)
        XCTAssertTrue(StreamSelector.candidates(for: protected).isEmpty)
        XCTAssertTrue(StreamSelector.unavailableReason(for: protected).contains("DRM"))
    }

    func testExplainsRegionBlockedTracks() throws {
        let blocked = try track(transcodings: "", policy: "BLOCK")
        XCTAssertTrue(StreamSelector.unavailableReason(for: blocked).contains("country"))
    }
}

final class ModelDecodingTests: XCTestCase {
    func testDecodesPlaylistWithStubTracks() throws {
        let json = #"""
        {"kind": "playlist", "id": 1524158182, "title": "out of spite", "secret_token": null,
         "tracks": [
           {"id": 1378985008, "kind": "track", "title": "crackshot", "artwork_url": "https://i1.sndcdn.com/artworks-x-large.jpg",
            "user": {"id": 1, "username": "Levi Ryan", "avatar_url": null}, "publisher_metadata": {"artist": "Levi Ryan"},
            "media": {"transcodings": []}, "purchase_url": "https://xxiii.bandcamp.com", "purchase_title": "support"},
           {"id": 1378976746, "kind": "track", "monetization_model": "NOT_APPLICABLE", "policy": "ALLOW", "purchase_url": "javascript:alert(1)"}
         ]}
        """#
        let playlist = try SCJSON.decode(SCPlaylist.self, from: Data(json.utf8))
        XCTAssertEqual(playlist.id, 1524158182)
        XCTAssertEqual(playlist.tracks?.count, 2)
        XCTAssertNotNil(playlist.tracks?[0].media)
        XCTAssertNil(playlist.tracks?[1].media)
        XCTAssertEqual(playlist.tracks?[0].displayArtist, "Levi Ryan")
        XCTAssertEqual(playlist.tracks?[0].artworkURL(size: "t500x500")?.absoluteString, "https://i1.sndcdn.com/artworks-x-t500x500.jpg")
        XCTAssertEqual(playlist.tracks?[1].displayTitle, "Track 1378976746")
        XCTAssertEqual(playlist.tracks?[0].purchasePageURL?.absoluteString, "https://xxiii.bandcamp.com")
        XCTAssertNil(playlist.tracks?[1].purchasePageURL)
    }

    func testDecodesSystemPlaylistsWithStringIDs() throws {
        let json = #"{"kind": "system-playlist", "id": "soundcloud:system-playlists:weekly", "title": "Weekly", "tracks": []}"#
        let playlist = try SCJSON.decode(SCPlaylist.self, from: Data(json.utf8))
        XCTAssertNil(playlist.id)
        XCTAssertEqual(playlist.title, "Weekly")
    }
}
