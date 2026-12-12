import Combine
import Foundation

struct TrackItem: Identifiable {
    enum State: Equatable {
        case resolving
        case queued
        case preparing
        case downloading(Double)
        case finishing
        case done(URL)
        case skipped(URL)
        case failed(String)
        case stopped
    }

    /// What is needed to look a pasted link up again (Retry Failed).
    struct ResolveRequest {
        let link: URL
        let folder: URL
        let playlistsInSubfolders: Bool
        let outputFormat: OutputFormat
    }

    let id = UUID()
    var title: String
    var subtitle: String
    var state: State
    var artworkURL: URL?
    var purchaseURL: URL?
    var formatLabel: String?
    var track: SCTrack?
    var album: String?
    var directory: URL?
    var outputFormat: OutputFormat = .aiff
    var resolveRequest: ResolveRequest?

    init(title: String, subtitle: String, state: State) {
        self.title = title
        self.subtitle = subtitle
        self.state = state
    }

    mutating func configure(with track: SCTrack, directory: URL, album: String?, format: OutputFormat) {
        self.track = track
        self.title = track.displayTitle
        self.subtitle = track.displayArtist
        self.artworkURL = track.artworkURL(size: "large")
        self.purchaseURL = track.purchasePageURL
        self.directory = directory
        self.album = album
        self.outputFormat = format
    }

    var isActive: Bool {
        switch state {
        case .preparing, .downloading, .finishing: return true
        default: return false
        }
    }

    var isFinished: Bool {
        switch state {
        case .done, .skipped, .failed, .stopped: return true
        default: return false
        }
    }

    var isFailed: Bool {
        switch state {
        case .failed: return true
        default: return false
        }
    }

    var isSaved: Bool {
        switch state {
        case .done, .skipped: return true
        default: return false
        }
    }

    var isRetryable: Bool {
        switch state {
        case .failed, .stopped: return track != nil || resolveRequest != nil
        default: return false
        }
    }
}

/// The list of tracks shown in the window and the work behind it: links are looked up one at a
/// time (to stay well under SoundCloud's rate limit), then up to three tracks download at once.
///
/// State is only touched on the main thread: the async entry points are `@MainActor`, and
/// progress from background downloads is hopped over with `DispatchQueue.main`.
final class DownloadQueue: ObservableObject {
    @Published private(set) var items: [TrackItem] = []
    @Published private(set) var isWorking = false
    @Published private(set) var accountStatus: AccountStatus

    static let maxParallelDownloads = 3

    static var defaultFolder: URL {
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Music/SoundCloud", isDirectory: true)
    }

    private let account: SoundCloudAccount?
    private let client: SoundCloudClient
    private var resolveTasks: [Task<Void, Never>] = []
    private var workersTask: Task<Void, Never>?
    private var activeResolves = 0 {
        didSet { refreshIsWorking() }
    }

    /// - Parameter accountStore: where the SoundCloud sign-in is kept; nil downloads signed out (the free streams).
    init(accountStore: AccountStoring? = nil) {
        // The account reports changes from its own executor; they reach this queue, once it exists, on the main thread.
        let reference = WeakQueueReference()
        let account = accountStore.map { (store: AccountStoring) -> SoundCloudAccount in
            SoundCloudAccount(store: store, onChange: { status in
                DispatchQueue.main.async { reference.queue?.accountStatus = status }
            })
        }
        self.account = account
        client = SoundCloudClient(account: account)
        accountStatus = account?.initialStatus ?? .signedOut
        reference.queue = self
    }

    var savedCount: Int { items.filter { $0.isSaved }.count }
    var failedCount: Int { items.filter { $0.isFailed }.count }
    var hasFinished: Bool { items.contains { $0.isFinished } }
    var hasRetryable: Bool { items.contains { $0.isRetryable } }

    // MARK: - SoundCloud sign-in

    /// Signs in with pasted cookie values; returns a warning to show, if any.
    func signIn(refreshText: String, accessText: String) async throws -> String? {
        try await client.signIn(refreshText: refreshText, accessText: accessText)
    }

    func signOut() {
        guard let account = account else { return }
        Task { await account.signOut() }
    }

    // MARK: - Actions (called from the UI, on the main thread)

    /// Adds every SoundCloud link found in `text`. Returns false if there were none.
    func add(text: String, folder: URL, playlistsInSubfolders: Bool, format: OutputFormat) -> Bool {
        let links = LinkParser.links(in: text)
        guard !links.isEmpty else { return false }
        var toResolve: [UUID] = []
        for link in links {
            var item = TrackItem(title: link.text, subtitle: "", state: .resolving)
            if let url = link.url {
                item.resolveRequest = TrackItem.ResolveRequest(link: url, folder: folder, playlistsInSubfolders: playlistsInSubfolders, outputFormat: format)
                toResolve.append(item.id)
            } else {
                item.state = .failed("Only soundcloud.com track and playlist links are supported.")
            }
            items.append(item)
        }
        startResolving(toResolve)
        return true
    }

    func stop() {
        resolveTasks.forEach { $0.cancel() }
        resolveTasks.removeAll()
        workersTask?.cancel()
        for index in items.indices where items[index].state == .queued || items[index].state == .resolving {
            items[index].state = .stopped
        }
    }

    func retryFailed() {
        var toResolve: [UUID] = []
        for index in items.indices where items[index].isRetryable {
            if items[index].track != nil {
                items[index].state = .queued
            } else {
                items[index].state = .resolving
                toResolve.append(items[index].id)
            }
        }
        startResolving(toResolve)
        startWorkersIfNeeded()
    }

    func clearFinished() {
        items.removeAll { $0.isFinished }
    }

    // MARK: - Looking links up

    private func startResolving(_ ids: [UUID]) {
        guard !ids.isEmpty else { return }
        activeResolves += 1
        let task: Task<Void, Never> = Task { @MainActor in
            for id in ids {
                if Task.isCancelled {
                    self.update(id) { $0.state = .stopped }
                } else {
                    await self.resolve(id)
                }
            }
            self.activeResolves -= 1
        }
        resolveTasks.append(task)
    }

    @MainActor
    private func resolve(_ id: UUID) async {
        guard let request = items.first(where: { $0.id == id })?.resolveRequest else { return }
        do {
            var link = request.link
            if LinkParser.isShortLink(link) {
                link = try await client.expandShortLink(link)
            }
            let resolved = try await client.resolve(link)
            // Stop may have been pressed while the answer was on its way.
            try Task.checkCancellation()
            switch resolved {
            case .track(let track):
                update(id) { item in
                    item.configure(with: track, directory: request.folder, album: nil, format: request.outputFormat)
                    item.state = .queued
                }
            case .playlist(let playlist):
                let entries = try await client.tracks(in: playlist)
                try Task.checkCancellation()
                let title = nonEmpty(playlist.title) ?? "Playlist"
                let directory = request.playlistsInSubfolders
                    ? request.folder.appendingPathComponent(FileNaming.sanitize(title), isDirectory: true)
                    : request.folder
                let newItems = entries.map { entry -> TrackItem in
                    var item = TrackItem(title: "Track \(entry.id)", subtitle: title, state: .failed("Unavailable — the track was removed, made private or is blocked."))
                    if let track = entry.track {
                        item.configure(with: track, directory: directory, album: title, format: request.outputFormat)
                        item.state = .queued
                    }
                    return item
                }
                if newItems.isEmpty {
                    update(id) { $0.state = .failed("This playlist is empty.") }
                } else {
                    replace(id, with: newItems)
                }
            case .unsupported(let kind):
                let message = kind == "user"
                    ? "This is a profile link. Paste a track or playlist link instead."
                    : "This kind of SoundCloud link isn't supported (\(kind.isEmpty ? "unknown" : kind))."
                update(id) { $0.state = .failed(message) }
            }
        } catch {
            let state: TrackItem.State = Net.isCancellation(error) || Task.isCancelled ? .stopped : .failed(error.localizedDescription)
            update(id) { $0.state = state }
        }
        startWorkersIfNeeded()
    }

    // MARK: - Downloading

    private func startWorkersIfNeeded() {
        guard workersTask == nil, items.contains(where: { $0.state == .queued }) else { return }
        workersTask = Task { @MainActor in
            await withTaskGroup(of: Void.self, returning: Void.self) { group in
                for _ in 0..<DownloadQueue.maxParallelDownloads {
                    group.addTask { await self.runWorker() }
                }
            }
            self.workersTask = nil
            self.refreshIsWorking()
            // Links resolved while the last workers were wrapping up.
            self.startWorkersIfNeeded()
        }
        refreshIsWorking()
    }

    @MainActor
    private func runWorker() async {
        while !Task.isCancelled, let index = items.firstIndex(where: { $0.state == .queued }) {
            items[index].state = .preparing
            await download(items[index].id)
        }
    }

    @MainActor
    private func download(_ id: UUID) async {
        guard let item = items.first(where: { $0.id == id }), let track = item.track, let directory = item.directory else { return }
        let downloader = TrackDownloader(client: client)
        do {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            let outcome = try await downloader.download(track: track, into: directory, album: item.album, format: item.outputFormat) { [weak self] progress in
                DispatchQueue.main.async { self?.apply(progress, to: id) }
            }
            switch outcome {
            case .saved(let url, let format):
                update(id) { item in
                    item.formatLabel = format
                    item.state = .done(url)
                }
            case .alreadyInFolder(let url):
                update(id) { $0.state = .skipped(url) }
            }
        } catch {
            let state: TrackItem.State = Net.isCancellation(error) || Task.isCancelled ? .stopped : .failed(error.localizedDescription)
            update(id) { $0.state = state }
        }
    }

    private func apply(_ progress: DownloadProgress, to id: UUID) {
        update(id) { item in
            // A progress tick that arrives late must not overwrite a finished state.
            guard item.isActive else { return }
            switch progress {
            case .preparing:
                item.state = .preparing
            case .downloading(let fraction, let format):
                item.formatLabel = format
                item.state = .downloading(fraction)
            case .finishing:
                item.state = .finishing
            }
        }
    }

    // MARK: - Helpers

    private func update(_ id: UUID, _ change: (inout TrackItem) -> Void) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        change(&items[index])
    }

    private func replace(_ id: UUID, with newItems: [TrackItem]) {
        guard let index = items.firstIndex(where: { $0.id == id }) else { return }
        items.replaceSubrange(index...index, with: newItems)
    }

    private func refreshIsWorking() {
        let working = activeResolves > 0 || workersTask != nil
        if isWorking != working {
            isWorking = working
        }
    }
}

/// Lets the account's change handler, made before the queue exists, reach the queue without keeping it alive.
private final class WeakQueueReference {
    weak var queue: DownloadQueue?
}
