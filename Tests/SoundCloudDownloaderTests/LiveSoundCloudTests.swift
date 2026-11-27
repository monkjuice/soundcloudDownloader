import AVFoundation
import XCTest
@testable import SoundCloudDownloader

/// End-to-end checks against the real soundcloud.com. They need the network and depend on
/// SoundCloud, so they only run when SC_LIVE_TESTS=1 (CI runs them in a separate, non-blocking step).
final class LiveSoundCloudTests: XCTestCase {
    override func setUpWithError() throws {
        try XCTSkipUnless(ProcessInfo.processInfo.environment["SC_LIVE_TESTS"] == "1", "Set SC_LIVE_TESTS=1 to run against soundcloud.com")
    }

    func testDownloadsAnAACTrackEndToEnd() async throws {
        try await downloadFlickermood(as: .original, expectedExtension: "m4a", minimumSize: 1_000_000)
    }

    func testDownloadsAnAACTrackAsAIFF() async throws {
        // 16-bit stereo 44.1 kHz is about 10 MB per minute.
        try await downloadFlickermood(as: .aiff, expectedExtension: "aiff", minimumSize: 30_000_000)
    }

    private func downloadFlickermood(as outputFormat: OutputFormat, expectedExtension: String, minimumSize: Int) async throws {
        let client = SoundCloudClient()
        guard case .track(let track) = try await client.resolve(URL(string: "https://soundcloud.com/forss/flickermood")!) else {
            return XCTFail("Expected a track")
        }
        let folder = try makeTemporaryFolder(self)
        let outcome = try await TrackDownloader(client: client).download(track: track, into: folder, album: nil, format: outputFormat) { _ in }
        guard case .saved(let file, let format) = outcome else {
            return XCTFail("Expected a new file, got \(outcome)")
        }
        let asset = AVURLAsset(url: file)
        let duration = try await asset.load(.duration).seconds
        let title = try await metadataString(.commonIdentifierTitle, in: try await asset.load(.commonMetadata))
        let size = try FileManager.default.attributesOfItem(atPath: file.path)[.size] as? Int ?? 0
        print("LIVE: \(file.lastPathComponent) | \(format) | \(size) bytes | \(String(format: "%.1f", duration)) s | title: \(title ?? "-")")

        XCTAssertEqual(file.pathExtension, expectedExtension)
        XCTAssertEqual(title, "Flickermood")
        XCTAssertEqual(duration, Double(track.duration ?? 0) / 1000, accuracy: 2)
        XCTAssertGreaterThan(size, minimumSize)
    }

    func testDownloadsAPrivateMP3TrackEndToEnd() async throws {
        let client = SoundCloudClient()
        let link = URL(string: "https://soundcloud.com/jaimemf/youtube-dl-test-video-a-y-baw/s-8Pjrp")!
        guard case .track(let track) = try await client.resolve(link) else {
            return XCTFail("Expected a track")
        }
        let folder = try makeTemporaryFolder(self)
        let outcome = try await TrackDownloader(client: client).download(track: track, into: folder, album: nil, format: .original) { _ in }
        guard case .saved(let file, let format) = outcome else {
            return XCTFail("Expected a new file, got \(outcome)")
        }
        let asset = AVURLAsset(url: file)
        let duration = try await asset.load(.duration).seconds
        print("LIVE: \(file.lastPathComponent) | \(format) | \(String(format: "%.1f", duration)) s")

        XCTAssertEqual(file.pathExtension, "mp3")
        XCTAssertEqual(duration, 9.9, accuracy: 1)
    }

    func testLoadsEveryTrackOfAPlaylist() async throws {
        let client = SoundCloudClient()
        guard case .playlist(let playlist) = try await client.resolve(URL(string: "https://soundcloud.com/leviryan/sets/out-of-spite")!) else {
            return XCTFail("Expected a playlist")
        }
        let entries = try await client.tracks(in: playlist)
        let playable = entries.filter { entry in entry.track.map { !StreamSelector.candidates(for: $0).isEmpty } ?? false }
        print("LIVE: playlist '\(playlist.title ?? "")' has \(entries.count) tracks, \(playable.count) downloadable")

        XCTAssertEqual(entries.count, playlist.tracks?.count)
        XCTAssertGreaterThan(entries.count, 5) // more than the 5 SoundCloud embeds in full
        XCTAssertEqual(playable.count, entries.count)
    }
}
