import AppKit
import SwiftUI

struct ContentView: View {
    @EnvironmentObject private var queue: DownloadQueue
    @AppStorage("outputFolderPath") private var outputFolderPath = DownloadQueue.defaultFolder.path
    @AppStorage("playlistsInSubfolders") private var playlistsInSubfolders = true
    @State private var linksText = ""
    @State private var inputMessage: String?

    private var outputFolder: URL {
        URL(fileURLWithPath: outputFolderPath, isDirectory: true)
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            linksEditor
            folderBar
            actionBar
            Divider()
            if queue.items.isEmpty {
                emptyState
            } else {
                List(queue.items) { item in
                    TrackRow(item: item)
                }
            }
            footer
        }
        .padding(16)
        .frame(minWidth: 640, minHeight: 560)
        .tint(.orange)
    }

    // MARK: - Sections

    private var linksEditor: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("SoundCloud links")
                .font(.headline)
            ZStack(alignment: .topLeading) {
                TextEditor(text: $linksText)
                    .font(.system(.body, design: .monospaced))
                if linksText.isEmpty {
                    Text("Paste a playlist link, or track links (one per line)\nhttps://soundcloud.com/artist/sets/playlist-name\nhttps://soundcloud.com/artist/track-name")
                        .font(.system(.body, design: .monospaced))
                        .foregroundColor(.secondary)
                        .padding(.leading, 5)
                        .allowsHitTesting(false)
                }
            }
            .frame(height: 120)
            .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.secondary.opacity(0.35), lineWidth: 1))
            if let message = inputMessage {
                Text(message)
                    .font(.caption)
                    .foregroundColor(.red)
            }
        }
    }

    private var folderBar: some View {
        HStack(spacing: 8) {
            Image(systemName: "folder.fill")
                .foregroundColor(.orange)
            Text(abbreviatedPath(outputFolder))
                .lineLimit(1)
                .truncationMode(.middle)
                .help(outputFolder.path)
            Button("Change…", action: chooseFolder)
            Button("Show", action: showFolder)
            Spacer()
            Toggle("Put each playlist in its own folder", isOn: $playlistsInSubfolders)
        }
    }

    private var actionBar: some View {
        HStack(spacing: 10) {
            Button(action: startDownload) {
                Label("Download", systemImage: "arrow.down.circle.fill")
            }
            .buttonStyle(.borderedProminent)
            .controlSize(.large)
            .keyboardShortcut(.return, modifiers: [.command])
            .disabled(linksText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            .help("Download (⌘↩)")

            if queue.isWorking {
                Button("Stop") { queue.stop() }
                    .controlSize(.large)
                ProgressView()
                    .controlSize(.small)
            }
            Spacer()
            if queue.hasRetryable {
                Button("Retry Failed") { queue.retryFailed() }
            }
            Button("Clear Finished") { queue.clearFinished() }
                .disabled(!queue.hasFinished)
        }
    }

    private var emptyState: some View {
        VStack(spacing: 8) {
            Image(systemName: "waveform")
                .font(.system(size: 40))
                .foregroundColor(.secondary)
            Text("Tracks you download will appear here.")
                .foregroundColor(.secondary)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private var footer: some View {
        Text(footerText)
            .font(.caption)
            .foregroundColor(.secondary)
    }

    private var footerText: String {
        guard !queue.items.isEmpty else {
            return "Saves the best quality SoundCloud streams: usually AAC 160 kbps (.m4a), otherwise MP3 128 kbps."
        }
        var text = "\(queue.savedCount) of \(queue.items.count) saved"
        if queue.failedCount > 0 {
            text += " · \(queue.failedCount) failed"
        }
        return text
    }

    // MARK: - Actions

    private func startDownload() {
        let folder = outputFolder
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        } catch {
            inputMessage = "Can't use the download folder: \(error.localizedDescription)"
            return
        }
        if queue.add(text: linksText, folder: folder, playlistsInSubfolders: playlistsInSubfolders) {
            linksText = ""
            inputMessage = nil
        } else {
            inputMessage = "No SoundCloud links found. They look like https://soundcloud.com/artist/track-name"
        }
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "Choose"
        panel.message = "Choose where downloaded tracks are saved"
        panel.directoryURL = outputFolder
        if panel.runModal() == .OK, let url = panel.url {
            outputFolderPath = url.path
        }
    }

    private func showFolder() {
        let folder = outputFolder
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        NSWorkspace.shared.open(folder)
    }

    private func abbreviatedPath(_ url: URL) -> String {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let path = url.path
        return path.hasPrefix(home) ? "~" + String(path.dropFirst(home.count)) : path
    }
}

struct TrackRow: View {
    let item: TrackItem

    var body: some View {
        HStack(spacing: 10) {
            ArtworkThumbnail(url: item.artworkURL)
            VStack(alignment: .leading, spacing: 3) {
                Text(item.title)
                    .lineLimit(1)
                Text(detailText)
                    .font(.caption)
                    .foregroundColor(item.isFailed ? Color.red : Color.secondary)
                    .lineLimit(2)
                if let fraction = downloadFraction {
                    ProgressView(value: fraction)
                }
            }
            Spacer(minLength: 8)
            statusAccessory
        }
        .padding(.vertical, 4)
    }

    private var downloadFraction: Double? {
        switch item.state {
        case .downloading(let fraction): return fraction
        default: return nil
        }
    }

    private var detailText: String {
        let artist = item.subtitle
        switch item.state {
        case .resolving: return "Looking up link…"
        case .queued: return join(artist, "Waiting")
        case .preparing: return join(artist, "Preparing…")
        case .downloading(let fraction): return join(artist, item.formatLabel, "\(Int(fraction * 100))%")
        case .finishing: return join(artist, item.formatLabel, "Saving…")
        case .done: return join(artist, item.formatLabel ?? "Saved")
        case .skipped: return join(artist, "Already in the folder")
        case .failed(let message): return message
        case .stopped: return join(artist, "Stopped")
        }
    }

    @ViewBuilder
    private var statusAccessory: some View {
        switch item.state {
        case .done(let url), .skipped(let url):
            Button {
                NSWorkspace.shared.activateFileViewerSelecting([url])
            } label: {
                Image(systemName: "magnifyingglass.circle.fill")
                    .font(.title2)
            }
            .buttonStyle(.borderless)
            .help("Show in Finder")
        case .failed:
            Image(systemName: "exclamationmark.triangle.fill")
                .foregroundColor(.orange)
        case .stopped:
            Image(systemName: "stop.circle")
                .foregroundColor(.secondary)
        case .queued:
            Image(systemName: "clock")
                .foregroundColor(.secondary)
        case .resolving, .preparing, .downloading, .finishing:
            ProgressView()
                .controlSize(.small)
        }
    }

    private func join(_ parts: String?...) -> String {
        parts.compactMap { nonEmpty($0) }.joined(separator: " · ")
    }
}

struct ArtworkThumbnail: View {
    let url: URL?

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 4)
                .fill(Color.secondary.opacity(0.15))
            Image(systemName: "music.note")
                .foregroundColor(.secondary)
            if let url = url {
                AsyncImage(url: url) { image in
                    image.resizable().scaledToFill()
                } placeholder: {
                    Color.clear
                }
            }
        }
        .frame(width: 40, height: 40)
        .clipShape(RoundedRectangle(cornerRadius: 4))
    }
}
