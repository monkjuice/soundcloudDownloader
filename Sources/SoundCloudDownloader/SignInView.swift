import AppKit
import SwiftUI

/// Where the person pastes soundcloud.com's sign-in cookies (see `SoundCloudAccount`).
struct SignInView: View {
    let queue: DownloadQueue
    @Environment(\.dismiss) private var dismiss
    @State private var refreshText = ""
    @State private var accessText = ""
    @State private var message: String?
    @State private var isChecking = false
    @State private var signInTask: Task<Void, Never>?

    private static let instructions = """
        Signed in, the app uses SoundCloud's HQ streams (AAC 256 kbps) where your plan and the track have them.

        1. Open a private window (Safari, Chrome: ⇧⌘N; Firefox: ⇧⌘P) and sign in on soundcloud.com.
        2. Open the web inspector (⌥⌘I; in Safari, first turn on the Develop menu in Safari's Advanced settings) and find Cookies > https://soundcloud.com (Chrome: Application tab; Safari, Firefox: Storage tab).
        3. Copy the value of oauth_refresh_token into the first box.
        4. Close the private window without signing out. The app now keeps that sign-in fresh by itself.

        Can't sign in privately? Paste only oauth_token from your normal browser into the second box. That works for up to a day.
        """

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Sign in to SoundCloud")
                .font(.headline)
            Text(Self.instructions)
                .fixedSize(horizontal: false, vertical: true)
            VStack(alignment: .leading, spacing: 4) {
                Text(verbatim: "oauth_refresh_token (renews itself):")
                SecureField("", text: $refreshText)
            }
            .disabled(isChecking)
            VStack(alignment: .leading, spacing: 4) {
                Text(verbatim: "oauth_token (only valid for a day):")
                SecureField("", text: $accessText)
            }
            .disabled(isChecking)
            if let message = message {
                Text(message)
                    .foregroundColor(isChecking ? Color.secondary : Color.red)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Text("Stored in your keychain and only sent to SoundCloud. Anyone with these values can use your account: don't share them.")
                .font(.caption)
                .foregroundColor(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HStack {
                if isChecking {
                    ProgressView()
                        .controlSize(.small)
                }
                Spacer()
                Button("Cancel", action: close)
                    .keyboardShortcut(.cancelAction)
                Button("Sign In", action: signIn)
                    .keyboardShortcut(.defaultAction)
                    .disabled(isChecking || (isBlank(refreshText) && isBlank(accessText)))
            }
        }
        .padding(20)
        .frame(width: 560)
        .onDisappear { signInTask?.cancel() }
    }

    private func signIn() {
        isChecking = true
        message = "Checking with SoundCloud…"
        let refresh = refreshText
        let access = accessText
        let queue = self.queue
        let task: Task<Void, Never> = Task { @MainActor in
            do {
                let warning = try await queue.signIn(refreshText: refresh, accessText: access)
                if let warning = warning {
                    let alert = NSAlert()
                    alert.messageText = "Sign in to SoundCloud"
                    alert.informativeText = warning
                    alert.alertStyle = .warning
                    alert.runModal()
                }
                dismiss()
            } catch {
                guard !Net.isCancellation(error) else { return }
                message = error.localizedDescription
                isChecking = false
            }
        }
        signInTask = task
    }

    private func close() {
        signInTask?.cancel()
        dismiss()
    }

    private func isBlank(_ text: String) -> Bool {
        text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }
}
