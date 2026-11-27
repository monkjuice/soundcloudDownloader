import XCTest
@testable import SoundCloudDownloader

final class HLSParserTests: XCTestCase {
    private let base = URL(string: "https://cdn.example/aac_160k/abc/playlist.m3u8?expires=1")!

    func testParsesAFragmentedMP4Playlist() {
        let text = """
        #EXTM3U
        #EXT-X-VERSION:7
        #EXT-X-TARGETDURATION:10
        #EXT-X-PLAYLIST-TYPE:VOD
        #EXT-X-MAP:URI="https://cdn.example/aac_160k/abc/init.mp4?expires=1&Policy=a~b_&Signature=x,y"
        #EXTINF:10.007800,
        https://cdn.example/aac_160k/abc/data000.m4s?expires=1
        #EXTINF:7.597324,
        data001.m4s
        #EXT-X-ENDLIST
        """
        let playlist = HLSParser.parseMedia(text, baseURL: base)
        XCTAssertEqual(playlist.initSegment?.absoluteString, "https://cdn.example/aac_160k/abc/init.mp4?expires=1&Policy=a~b_&Signature=x,y")
        XCTAssertEqual(playlist.segments.map { $0.absoluteString }, [
            "https://cdn.example/aac_160k/abc/data000.m4s?expires=1",
            "https://cdn.example/aac_160k/abc/data001.m4s",
        ])
        XCTAssertFalse(playlist.isEncrypted)
    }

    func testHandlesWindowsLineEndings() {
        let playlist = HLSParser.parseMedia("#EXTM3U\r\n#EXTINF:2.0,\r\na.mp3\r\n#EXTINF:2.0,\r\nb.mp3\r\n", baseURL: base)
        XCTAssertEqual(playlist.segments.map { $0.lastPathComponent }, ["a.mp3", "b.mp3"])
        XCTAssertNil(playlist.initSegment)
    }

    func testDetectsEncryptedStreams() {
        XCTAssertTrue(HLSParser.parseMedia("#EXT-X-KEY:METHOD=AES-128,URI=\"key\"\nseg.ts", baseURL: base).isEncrypted)
        XCTAssertFalse(HLSParser.parseMedia("#EXT-X-KEY:METHOD=NONE\nseg.ts", baseURL: base).isEncrypted)
    }

    func testPicksTheHighestBandwidthVariant() {
        let master = """
        #EXTM3U
        #EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=999999,BANDWIDTH=64000,CODECS="mp4a.40.2"
        low/playlist.m3u8
        #EXT-X-STREAM-INF:BANDWIDTH=160000,CODECS="mp4a.40.2"
        high/playlist.m3u8
        """
        XCTAssertTrue(HLSParser.isMasterPlaylist(master))
        XCTAssertEqual(HLSParser.bestVariant(in: master, baseURL: base)?.absoluteString, "https://cdn.example/aac_160k/abc/high/playlist.m3u8")
    }

    func testReadsQuotedAndBareAttributes() {
        let line = #"#EXT-X-STREAM-INF:AVERAGE-BANDWIDTH=1,BANDWIDTH=128000,CODECS="mp4a.40.2,opus""#
        XCTAssertEqual(HLSParser.attribute("BANDWIDTH", in: line), "128000")
        XCTAssertEqual(HLSParser.attribute("CODECS", in: line), "mp4a.40.2,opus")
        XCTAssertNil(HLSParser.attribute("URI", in: line))
    }
}
