// swift-tools-version:5.5
// Used for running the unit tests (`swift test`) and for opening the project in Xcode.
// The double-clickable app itself is produced by build.sh, which needs only the command line tools.
import PackageDescription

let package = Package(
    name: "SoundCloudDownloader",
    platforms: [.macOS(.v12)],
    targets: [
        .executableTarget(
            name: "SoundCloudDownloader",
            path: "Sources/SoundCloudDownloader"
        ),
        .testTarget(
            name: "SoundCloudDownloaderTests",
            dependencies: ["SoundCloudDownloader"],
            path: "Tests/SoundCloudDownloaderTests",
            resources: [.copy("Fixtures")]
        ),
    ]
)
