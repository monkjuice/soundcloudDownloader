import Foundation

/// Small NSRegularExpression helpers (the Swift `Regex` type needs macOS 13).
enum TextMatch {
    /// The first capture group of the first match, if any.
    static func firstCapture(of pattern: String, in text: String, options: NSRegularExpression.Options = []) -> String? {
        captures(of: pattern, in: text, options: options).first
    }

    /// The first capture group of every match.
    static func captures(of pattern: String, in text: String, options: NSRegularExpression.Options = []) -> [String] {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: options) else { return [] }
        let matches = regex.matches(in: text, range: NSRange(text.startIndex..., in: text))
        return matches.compactMap { (match: NSTextCheckingResult) -> String? in
            guard match.numberOfRanges > 1, let range = Range(match.range(at: 1), in: text) else { return nil }
            return String(text[range])
        }
    }

    /// The whole text of every match.
    static func matches(of pattern: String, in text: String, options: NSRegularExpression.Options = []) -> [String] {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: options) else { return [] }
        let matches = regex.matches(in: text, range: NSRange(text.startIndex..., in: text))
        return matches.compactMap { (match: NSTextCheckingResult) -> String? in
            guard let range = Range(match.range, in: text) else { return nil }
            return String(text[range])
        }
    }
}
