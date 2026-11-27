import AVFoundation
import XCTest
@testable import SoundCloudDownloader

final class AIFFWriterTests: XCTestCase {
    func testStoresSampleRatesAs80BitExtendedFloats() {
        XCTAssertEqual([UInt8](AIFFWriter.extended80(44100)), [0x40, 0x0E, 0xAC, 0x44, 0, 0, 0, 0, 0, 0])
        XCTAssertEqual([UInt8](AIFFWriter.extended80(48000)), [0x40, 0x0E, 0xBB, 0x80, 0, 0, 0, 0, 0, 0])
    }

    func testRoundsAndClampsSamplesTo16Bits() {
        XCTAssertEqual(AIFFWriter.pcm16(0), 0)
        XCTAssertEqual(AIFFWriter.pcm16(1), 32767)
        XCTAssertEqual(AIFFWriter.pcm16(-1), -32767)
        XCTAssertEqual(AIFFWriter.pcm16(0.5), 16384)
        XCTAssertEqual(AIFFWriter.pcm16(1.5), 32767)
        XCTAssertEqual(AIFFWriter.pcm16(-2), -32768)
        XCTAssertEqual(AIFFWriter.pcm16(.nan), 0)
    }

    /// The fixture is a near-full-scale square wave in AAC; decoding overshoots full scale by
    /// several dB, the way loud masters on SoundCloud do.
    func testLimitsOvershootingPeaksInsteadOfClipping() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("hot.aiff")

        let reduction = try await AIFFWriter.convert(audio: try Fixtures.url("hot-aac", "mp4"), to: destination, metadata: TrackMetadata(title: "Hot", artist: "A", album: nil, artwork: nil))
        XCTAssertLessThan(reduction, -0.5)

        let samples = try pcmSamples(ofAIFF: destination)
        let loudest = samples.map { abs(Int($0)) }.max() ?? 0
        XCTAssertLessThanOrEqual(loudest, 32734, "no sample may sit on the 16-bit rails")
        XCTAssertGreaterThan(loudest, 32000, "peaks should be limited to just under full scale")
        let duration = try await AVURLAsset(url: destination).load(.duration)
        XCTAssertEqual(duration.seconds, 1.0, accuracy: 0.1)
    }

    /// Feeds AVFoundation's own decode of the hot fixture straight into the limiter and reports
    /// in detail if any sample still exceeds the ceiling.
    func testLimiterCapsWhatAVFoundationDecodes() async throws {
        let asset = AVURLAsset(url: try Fixtures.url("hot-aac", "mp4"))
        let tracks = try await asset.loadTracks(withMediaType: .audio)
        let track = try XCTUnwrap(tracks.first)
        var limiter: PeakLimiter?
        var input: [Float] = []
        var output: [Float] = []
        var buffers: [String] = []
        try AIFFWriter.decode(asset, track: track) { samples, description in
            if limiter == nil {
                limiter = PeakLimiter(channels: Int(description.mChannelsPerFrame), sampleRate: description.mSampleRate)
            }
            if buffers.count < 6 {
                buffers.append("\(samples.count) floats, \(description.mChannelsPerFrame) ch, \(description.mSampleRate) Hz, \(description.mBytesPerFrame) B/frame, flags \(description.mFormatFlags)")
            }
            input.append(contentsOf: samples)
            limiter?.process(samples, into: &output)
        }
        var finished = try XCTUnwrap(limiter)
        finished.finish(into: &output)

        XCTAssertEqual(output.count, input.count, "buffers: \(buffers)")
        let magnitudes = output.map { abs($0) }
        let loudest = magnitudes.max() ?? 0
        if loudest > 0.999 + 1e-6, let index = magnitudes.firstIndex(of: loudest) {
            let channels = finished.channels
            let frame = index / channels
            let frameInput = (0..<channels).map { input[frame * channels + $0] }
            XCTFail("output \(output[index]) at sample \(index) (frame \(frame)); input frame \(frameInput), output frame \((0..<channels).map { output[frame * channels + $0] }); input peak \(input.map { abs($0) }.max() ?? 0); \(input.count) samples; buffers: \(buffers)")
        }
    }

    func testLeavesTracksWithoutOvershootsAtTheirLevel() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("quiet.aiff")
        let reduction = try await AIFFWriter.convert(audio: try Fixtures.url("sine-untagged", "mp3"), to: destination, metadata: TrackMetadata(title: "Quiet", artist: "A", album: nil, artwork: nil))
        XCTAssertEqual(reduction, 0)
    }

    /// Reads the 16-bit big-endian samples from the SSND chunk, which `AIFFWriter` always writes
    /// straight after its fixed 54-byte header.
    private func pcmSamples(ofAIFF url: URL) throws -> [Int16] {
        let data = try Data(contentsOf: url)
        XCTAssertEqual(String(decoding: data[38..<42], as: UTF8.self), "SSND")
        let chunkSize = data[42..<46].reduce(0) { $0 << 8 | Int($1) }
        let audio = data[54..<(46 + chunkSize)]
        return stride(from: audio.startIndex, to: audio.endIndex - 1, by: 2).map { index in
            Int16(bitPattern: UInt16(audio[index]) << 8 | UInt16(audio[index + 1]))
        }
    }

    func testConvertsHLSFragmentsToATaggedAIFF() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("song.aiff")
        let metadata = TrackMetadata(title: "Test Title", artist: "Test Artist", album: "Test Album", artwork: try Fixtures.jpeg())

        try await AIFFWriter.convert(audio: try Fixtures.url("hls-fmp4-sample", "mp4"), to: destination, metadata: metadata)

        let data = try Data(contentsOf: destination)
        XCTAssertEqual(String(decoding: data.prefix(4), as: UTF8.self), "FORM")
        XCTAssertEqual(String(decoding: data[8..<12], as: UTF8.self), "AIFF")
        let formSize = data[4..<8].reduce(0) { $0 << 8 | Int($1) }
        XCTAssertEqual(formSize, data.count - 8)

        let asset = AVURLAsset(url: destination)
        let duration = try await asset.load(.duration)
        XCTAssertEqual(duration.seconds, 2.0, accuracy: 0.1)

        let tracks = try await asset.loadTracks(withMediaType: .audio)
        let track = try XCTUnwrap(tracks.first)
        let formats = try await track.load(.formatDescriptions)
        let description = try XCTUnwrap(formats.first.flatMap { CMAudioFormatDescriptionGetStreamBasicDescription($0)?.pointee })
        XCTAssertEqual(description.mFormatID, kAudioFormatLinearPCM)
        XCTAssertEqual(description.mBitsPerChannel, 16)
        XCTAssertEqual(description.mChannelsPerFrame, 2)
        XCTAssertEqual(description.mSampleRate, 44100)

        let items = try await asset.load(.commonMetadata)
        let title = try await metadataString(.commonIdentifierTitle, in: items)
        let artist = try await metadataString(.commonIdentifierArtist, in: items)
        XCTAssertEqual(title, "Test Title")
        XCTAssertEqual(artist, "Test Artist")
        XCTAssertFalse(AVMetadataItem.metadataItems(from: items, filteredByIdentifier: .commonIdentifierArtwork).isEmpty)
    }

    func testConvertsMP3ToAIFF() async throws {
        let folder = try makeTemporaryFolder(self)
        let destination = folder.appendingPathComponent("song.aiff")
        // Three text frames and no picture make an odd-length ID3 tag, which needs a pad byte.
        let metadata = TrackMetadata(title: "Odd", artist: "A", album: "B", artwork: nil)
        XCTAssertEqual(ID3Writer.tag(for: metadata).count % 2, 1)

        try await AIFFWriter.convert(audio: try Fixtures.url("sine-untagged", "mp3"), to: destination, metadata: metadata)

        let data = try Data(contentsOf: destination)
        XCTAssertEqual(data.count % 2, 0)
        XCTAssertEqual(data[4..<8].reduce(0) { $0 << 8 | Int($1) }, data.count - 8)
        let duration = try await AVURLAsset(url: destination).load(.duration)
        XCTAssertEqual(duration.seconds, 1.0, accuracy: 0.15)
    }
}
