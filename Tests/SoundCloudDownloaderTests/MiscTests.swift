import XCTest
@testable import SoundCloudDownloader

final class FileNamingTests: XCTestCase {
    func testNamesFilesArtistDashTitle() {
        XCTAssertEqual(FileNaming.baseName(artist: "Levi Ryan", title: "crackshot w/gl0wrm"), "Levi Ryan - crackshot w-gl0wrm")
    }

    func testDoesNotRepeatAnArtistTheTitleAlreadyNames() {
        XCTAssertEqual(FileNaming.baseName(artist: "Label", title: "Artist - Song"), "Artist - Song")
        XCTAssertEqual(FileNaming.baseName(artist: "Forss", title: "Forss Flickermood"), "Forss Flickermood")
        XCTAssertEqual(FileNaming.baseName(artist: "Lev", title: "Levitating"), "Lev - Levitating")
    }

    func testSanitizesUnsafeCharacters() {
        XCTAssertEqual(FileNaming.sanitize("  ..hidden: a/b\u{0007}\n  c.  "), "hidden- a-b c")
        XCTAssertEqual(FileNaming.sanitize("..."), "Untitled")
        let long = FileNaming.sanitize(String(repeating: "ü", count: 300))
        XCTAssertLessThanOrEqual(long.utf8.count, 200)
        XCTAssertFalse(long.isEmpty)
    }

    func testFindsExistingDownloadsAndPicksFreeNames() throws {
        let folder = try makeTemporaryFolder(self)
        let first = folder.appendingPathComponent("Artist - Song.m4a")
        let streamed = OutputFormat.original.existingFileExtensions
        XCTAssertNil(FileNaming.existingAudioFile(baseName: "Artist - Song", extensions: streamed, in: folder))
        XCTAssertEqual(FileNaming.availableURL(for: first), first)

        try Data().write(to: first)
        XCTAssertEqual(FileNaming.existingAudioFile(baseName: "Artist - Song", extensions: streamed, in: folder), first)
        // Switching to AIFF fetches tracks again that were only saved as .m4a before.
        XCTAssertNil(FileNaming.existingAudioFile(baseName: "Artist - Song", extensions: OutputFormat.aiff.existingFileExtensions, in: folder))
        // Opus-only tracks can't become AIFF, so their .opus file counts as done in AIFF mode too.
        let opus = folder.appendingPathComponent("Other - Track.opus")
        try Data().write(to: opus)
        XCTAssertEqual(FileNaming.existingAudioFile(baseName: "Other - Track", extensions: OutputFormat.aiff.existingFileExtensions, in: folder), opus)
        XCTAssertEqual(FileNaming.availableURL(for: first).lastPathComponent, "Artist - Song (2).m4a")

        try Data().write(to: folder.appendingPathComponent("Artist - Song (2).m4a"))
        XCTAssertEqual(FileNaming.availableURL(for: first).lastPathComponent, "Artist - Song (3).m4a")
    }
}

final class ClientIDScraperTests: XCTestCase {
    func testOnlyFollowsSoundCloudsOwnScripts() {
        let html = """
        <script src="https://dwt.soundcloud.com/tags.js"></script>
        <script crossorigin src="https://a-v2.sndcdn.com/assets/0-3810ccab.js"></script>
        <script src="https://cdn.cookielaw.org/consent/otSDKStub.js"></script>
        <script crossorigin src="https://a-v2.sndcdn.com/assets/55-42741096.js"></script>
        """
        XCTAssertEqual(ClientIDScraper.scriptURLs(in: html).map { $0.lastPathComponent }, ["0-3810ccab.js", "55-42741096.js"])
    }

    func testFindsTheClientIDInEitherForm() {
        XCTAssertEqual(ClientIDScraper.clientID(in: #"...,client_id:"abcdefghijklmnopqrstuvwxyz012345",env:"production"..."#), "abcdefghijklmnopqrstuvwxyz012345")
        XCTAssertEqual(ClientIDScraper.clientID(in: "fetch('/x?client_id=ABCDEFGHIJKLMNOPQRSTUVWXYZ012345&app=1')"), "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345")
        XCTAssertNil(ClientIDScraper.clientID(in: #"client_id:"tooShort""#))
    }
}

final class NetTests: XCTestCase {
    func testAppendsToAnExistingQuery() {
        let url = URL(string: "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/x/stream/hls?secret_token=s-8Pjrp")!
        XCTAssertEqual(
            Net.appendingQuery([("client_id", "abc")], to: url).absoluteString,
            "https://api-v2.soundcloud.com/media/soundcloud:tracks:1/x/stream/hls?secret_token=s-8Pjrp&client_id=abc"
        )
    }

    func testEncodesValuesStrictly() {
        let url = Net.appendingQuery([("url", "https://soundcloud.com/a/b?x=1&y=2+3")], to: URL(string: "https://api-v2.soundcloud.com/resolve")!)
        XCTAssertEqual(url.absoluteString, "https://api-v2.soundcloud.com/resolve?url=https%3A%2F%2Fsoundcloud.com%2Fa%2Fb%3Fx%3D1%26y%3D2%2B3")
    }

    func testSplitsIntoChunks() {
        XCTAssertEqual(Array(1...5).chunked(into: 2), [[1, 2], [3, 4], [5]])
        XCTAssertEqual([Int]().chunked(into: 50), [])
    }
}

final class DownloadQueueTests: XCTestCase {
    func testReportsWhenNoLinksWereFound() {
        let queue = DownloadQueue()
        XCTAssertFalse(queue.add(text: "nothing to see here", folder: FileManager.default.temporaryDirectory, playlistsInSubfolders: true, format: .aiff))
        XCTAssertTrue(queue.items.isEmpty)
    }

    func testShowsUnsupportedSoundCloudLinksAsFailed() {
        let queue = DownloadQueue()
        XCTAssertTrue(queue.add(text: "https://w.soundcloud.com/player/?url=x", folder: FileManager.default.temporaryDirectory, playlistsInSubfolders: true, format: .aiff))
        XCTAssertEqual(queue.items.count, 1)
        XCTAssertEqual(queue.failedCount, 1)
        XCTAssertFalse(queue.hasRetryable)
    }
}
