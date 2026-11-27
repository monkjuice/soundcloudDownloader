import Foundation

enum FileNaming {
    /// Extensions this app can produce; a file with any of them counts as "already downloaded".
    static let audioExtensions = ["m4a", "mp3", "opus", "aac", "ts"]

    /// "Artist - Title", unless the title already names the artist, as SoundCloud titles often do
    /// ("Artist - Song").
    static func baseName(artist: String, title: String) -> String {
        let cleanTitle = title.trimmingCharacters(in: .whitespacesAndNewlines)
        let cleanArtist = artist.trimmingCharacters(in: .whitespacesAndNewlines)
        let titleNamesArtist = cleanTitle.contains(" - ") || cleanTitle.lowercased().hasPrefix(cleanArtist.lowercased() + " ")
        let name = cleanArtist.isEmpty || titleNamesArtist ? cleanTitle : "\(cleanArtist) - \(cleanTitle)"
        return sanitize(name)
    }

    /// Makes a string safe as a macOS file or folder name.
    static func sanitize(_ raw: String, maxBytes: Int = 200) -> String {
        // "/" separates paths and Finder shows ":" as "/", so neither may appear in a name.
        var name = raw.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
        name = String(name.unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) })
        name = name.components(separatedBy: .whitespacesAndNewlines).filter { !$0.isEmpty }.joined(separator: " ")
        // A leading dot would hide the file.
        name = name.trimmingCharacters(in: CharacterSet(charactersIn: ". "))
        // APFS allows 255 bytes per name; leave room for " (2)" and the extension.
        while name.utf8.count > maxBytes {
            name.removeLast()
        }
        name = name.trimmingCharacters(in: CharacterSet(charactersIn: ". "))
        return name.isEmpty ? "Untitled" : name
    }

    static func existingAudioFile(baseName: String, in directory: URL) -> URL? {
        for ext in audioExtensions {
            let candidate = directory.appendingPathComponent("\(baseName).\(ext)")
            if FileManager.default.fileExists(atPath: candidate.path) {
                return candidate
            }
        }
        return nil
    }

    /// `url` itself if nothing is there yet, otherwise "Name (2).ext", "Name (3).ext", …
    static func availableURL(for url: URL) -> URL {
        let fileManager = FileManager.default
        guard fileManager.fileExists(atPath: url.path) else { return url }
        let directory = url.deletingLastPathComponent()
        let base = url.deletingPathExtension().lastPathComponent
        let ext = url.pathExtension
        var number = 2
        while true {
            let name = ext.isEmpty ? "\(base) (\(number))" : "\(base) (\(number)).\(ext)"
            let candidate = directory.appendingPathComponent(name)
            if !fileManager.fileExists(atPath: candidate.path) {
                return candidate
            }
            number += 1
        }
    }
}
