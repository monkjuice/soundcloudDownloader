import AppKit
import SwiftUI

@main
struct SoundCloudDownloaderApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @StateObject private var queue = DownloadQueue(accountStore: KeychainAccountStore())

    var body: some Scene {
        WindowGroup("SoundCloud Downloader") {
            ContentView()
                .environmentObject(queue)
        }
        .commands {
            // A single window keeps a single, unambiguous download queue.
            CommandGroup(replacing: .newItem) {}
        }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        true
    }
}
