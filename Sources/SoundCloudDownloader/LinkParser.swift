import Foundation

/// A SoundCloud link found in the pasted text. `url` is nil when the link points somewhere this app
/// can't handle (embeds, the API host, …), so the UI can say so instead of silently dropping it.
struct FoundLink: Equatable {
    let text: String
    let url: URL?
}

enum LinkParser {
    /// Finds every SoundCloud link in free text (one per line, comma separated, or mixed with other
    /// text), normalized and without duplicates, in the order they appear.
    static func links(in text: String) -> [FoundLink] {
        let pattern = #"(?<![a-z0-9.-])(?:https?://)?(?:[a-z0-9-]+\.)*soundcloud\.com/[^\s<>"'()\[\]{}|\\^`,]+"#
        var seen = Set<String>()
        var result: [FoundLink] = []
        for raw in TextMatch.matches(of: pattern, in: text, options: [.caseInsensitive]) {
            let url = normalize(raw)
            let key = url?.absoluteString ?? raw
            if seen.insert(key).inserted {
                result.append(FoundLink(text: raw, url: url))
            }
        }
        return result
    }

    /// Rewrites a link into the form SoundCloud's resolve endpoint accepts: https, bare
    /// "soundcloud.com" host, no query or fragment, no trailing slash. The resolver answers 404 for
    /// "www." / "m." hosts, tracking parameters and trailing slashes. Private links keep their
    /// secret token because it is a path component ("/artist/track/s-AbCdE").
    static func normalize(_ raw: String) -> URL? {
        var text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        while let last = text.last, ".;:!?".contains(last) {
            text.removeLast()
        }
        if !text.lowercased().hasPrefix("http://") && !text.lowercased().hasPrefix("https://") {
            text = "https://" + text
        }
        guard var components = URLComponents(string: text), let host = components.host?.lowercased() else {
            return nil
        }
        switch host {
        case "soundcloud.com", "www.soundcloud.com", "m.soundcloud.com":
            components.host = "soundcloud.com"
        case "on.soundcloud.com":
            components.host = host // share short link, expanded with a request before resolving
        default:
            return nil
        }
        components.scheme = "https"
        components.query = nil
        components.fragment = nil
        components.port = nil
        var path = components.path
        while path.count > 1 && path.hasSuffix("/") {
            path.removeLast()
        }
        guard path.count > 1 else { return nil }
        components.path = path
        return components.url
    }

    static func isShortLink(_ url: URL) -> Bool {
        url.host == "on.soundcloud.com"
    }
}
