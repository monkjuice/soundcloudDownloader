import XCTest
@testable import SoundCloudDownloader

final class LinkParserTests: XCTestCase {
    func testFindsLinksInMixedTextNormalizesAndDeduplicates() {
        let text = """
        Check these out:
        https://www.soundcloud.com/forss/flickermood/?si=abc123&utm_source=clipboard
        m.soundcloud.com/leviryan/sets/out-of-spite#t=0:30
        (https://soundcloud.com/forss/flickermood).
        """
        let links = LinkParser.links(in: text)
        XCTAssertEqual(links.map { $0.url?.absoluteString }, [
            "https://soundcloud.com/forss/flickermood",
            "https://soundcloud.com/leviryan/sets/out-of-spite",
        ])
    }

    func testAcceptsCommaSeparatedLinks() {
        let links = LinkParser.links(in: "soundcloud.com/a/one,soundcloud.com/b/two")
        XCTAssertEqual(links.map { $0.url?.absoluteString }, [
            "https://soundcloud.com/a/one",
            "https://soundcloud.com/b/two",
        ])
    }

    func testKeepsTheSecretTokenOfPrivateLinks() {
        let url = LinkParser.normalize("https://soundcloud.com/jaimemf/youtube-dl-test-video-a-y-baw/s-8Pjrp?si=x")
        XCTAssertEqual(url?.absoluteString, "https://soundcloud.com/jaimemf/youtube-dl-test-video-a-y-baw/s-8Pjrp")
    }

    func testReportsSoundCloudLinksItCannotHandle() {
        let links = LinkParser.links(in: "https://w.soundcloud.com/player/?url=https%3A%2F%2Fapi.soundcloud.com%2Ftracks%2F293")
        XCTAssertEqual(links.count, 1)
        XCTAssertNil(links.first?.url)
    }

    func testIgnoresOtherSites() {
        XCTAssertTrue(LinkParser.links(in: "https://youtube.com/watch?v=1 and notsoundcloud.com/a/b").isEmpty)
    }

    func testRejectsTheBareHomePage() {
        XCTAssertNil(LinkParser.normalize("https://soundcloud.com/"))
    }

    func testRecognizesShareShortLinks() throws {
        let url = try XCTUnwrap(LinkParser.normalize("https://on.soundcloud.com/AbCd1234"))
        XCTAssertTrue(LinkParser.isShortLink(url))
        XCTAssertFalse(LinkParser.isShortLink(try XCTUnwrap(LinkParser.normalize("soundcloud.com/forss/flickermood"))))
    }
}
