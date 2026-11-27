import Foundation

enum Net {
    /// soundcloud.com serves its normal web page (which holds the client id) to a regular browser.
    static let userAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/15.2 Safari/605.1.15"

    static let session: URLSession = {
        let configuration = URLSessionConfiguration.default
        configuration.httpAdditionalHeaders = ["User-Agent": userAgent]
        configuration.timeoutIntervalForRequest = 30
        return URLSession(configuration: configuration)
    }()

    static func data(from url: URL, session: URLSession = Net.session) async throws -> Data {
        let (data, response) = try await session.data(from: url)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else { throw SCError.http(status) }
        return data
    }

    static func text(from url: URL, session: URLSession = Net.session) async throws -> String {
        let body = try await data(from: url, session: session)
        return String(decoding: body, as: UTF8.self)
    }

    /// Like `data(from:)`, retrying network hiccups and server errors a couple of times; a long
    /// playlist makes thousands of segment requests, and one dropped connection shouldn't fail a track.
    static func dataWithRetry(from url: URL, session: URLSession = Net.session, attempts: Int = 3) async throws -> Data {
        var attempt = 1
        while true {
            do {
                return try await data(from: url, session: session)
            } catch {
                guard attempt < attempts, isTransient(error) else { throw error }
                attempt += 1
                try await Task.sleep(nanoseconds: UInt64(attempt) * 1_000_000_000)
            }
        }
    }

    /// Downloads a single file with progress reporting, moving it to `destination` when complete.
    static func download(
        from url: URL,
        to destination: URL,
        session: URLSession = Net.session,
        progress: @escaping (Double) -> Void
    ) async throws {
        let box = DownloadTaskBox()
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
                let task = session.downloadTask(with: url) { temporaryURL, response, error in
                    box.finish()
                    if let error = error {
                        continuation.resume(throwing: error)
                        return
                    }
                    let status = (response as? HTTPURLResponse)?.statusCode ?? 0
                    guard (200..<300).contains(status), let temporaryURL = temporaryURL else {
                        continuation.resume(throwing: SCError.http(status))
                        return
                    }
                    // The temporary file is deleted when this handler returns, so move it now.
                    do {
                        try? FileManager.default.removeItem(at: destination)
                        try FileManager.default.moveItem(at: temporaryURL, to: destination)
                        continuation.resume()
                    } catch {
                        continuation.resume(throwing: error)
                    }
                }
                box.start(task, progress: progress)
            }
        } onCancel: {
            box.cancel()
        }
    }

    static func isTransient(_ error: Error) -> Bool {
        if let urlError = error as? URLError {
            return urlError.code != .cancelled
        }
        if case SCError.http(let status) = error {
            return status >= 500
        }
        return false
    }

    static func isCancellation(_ error: Error) -> Bool {
        if error is CancellationError { return true }
        if let urlError = error as? URLError, urlError.code == .cancelled { return true }
        return false
    }

    /// Appends query parameters, percent-encoding values strictly: URLComponents leaves "&", "+"
    /// and "/" unescaped in values, which would corrupt the `url` parameter of the resolve endpoint.
    static func appendingQuery(_ items: [(String, String)], to url: URL) -> URL {
        guard !items.isEmpty, var components = URLComponents(url: url, resolvingAgainstBaseURL: false) else { return url }
        let encoded = items.map { "\(strictlyEncoded($0.0))=\(strictlyEncoded($0.1))" }.joined(separator: "&")
        if let existing = components.percentEncodedQuery, !existing.isEmpty {
            components.percentEncodedQuery = existing + "&" + encoded
        } else {
            components.percentEncodedQuery = encoded
        }
        return components.url ?? url
    }

    static func strictlyEncoded(_ value: String) -> String {
        let allowed = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~")
        return value.addingPercentEncoding(withAllowedCharacters: allowed) ?? value
    }
}

/// Holds a download task and its progress observation so both the completion handler and the
/// cancellation handler (which run on other threads) can reach them.
private final class DownloadTaskBox: @unchecked Sendable {
    private let lock = NSLock()
    private var task: URLSessionTask?
    private var observation: NSKeyValueObservation?
    private var cancelled = false
    private var lastReported = -1.0

    func start(_ task: URLSessionDownloadTask, progress: @escaping (Double) -> Void) {
        lock.lock()
        defer { lock.unlock() }
        self.task = task
        observation = task.progress.observe(\.fractionCompleted, options: [.new]) { [weak self] taskProgress, _ in
            guard let self = self else { return }
            let fraction = taskProgress.fractionCompleted
            self.lock.lock()
            let shouldReport = fraction - self.lastReported >= 0.01 || fraction >= 1
            if shouldReport { self.lastReported = fraction }
            self.lock.unlock()
            if shouldReport { progress(fraction) }
        }
        task.resume()
        if cancelled { task.cancel() }
    }

    func cancel() {
        lock.lock()
        cancelled = true
        let task = self.task
        lock.unlock()
        task?.cancel()
    }

    func finish() {
        lock.lock()
        observation?.invalidate()
        observation = nil
        lock.unlock()
    }
}
