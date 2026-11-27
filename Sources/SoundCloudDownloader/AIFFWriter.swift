import AVFoundation
import Foundation

/// Decodes a downloaded stream (AAC or MP3) to 16-bit PCM and writes it as an AIFF file with an
/// ID3 chunk for the tags. AIFF is what DJ software and every Pioneer CDJ generation read, and it
/// keeps tags and artwork (WAV tags are poorly supported).
///
/// Loud masters decode to peaks above full scale: lossy coding overshoots, and a track measured
/// on 2026-11-27 peaked at +2.3 dBFS. A player keeps those peaks in floating point, but a 16-bit
/// file can't hold them, so a plain conversion clips every one of them. Turning the whole track
/// down instead (version 1.1) made it audibly quieter, so the samples now pass through
/// `PeakLimiter`, which lowers the level only around the peaks.
enum AIFFWriter {
    /// Returns the deepest gain reduction the limiter applied, in dB (0 when nothing overshot).
    @discardableResult
    static func convert(audio source: URL, to destination: URL, metadata: TrackMetadata) async throws -> Double {
        let asset = AVURLAsset(url: source)
        guard let track = try await asset.loadTracks(withMediaType: .audio).first else {
            throw TaggingError.noAudio
        }

        // The header's sizes are only known at the end; reserve its space and fill it in last.
        guard FileManager.default.createFile(atPath: destination.path, contents: Data(count: headerSize)) else {
            throw CocoaError(.fileWriteUnknown, userInfo: [NSFilePathErrorKey: destination.path])
        }
        let handle = try FileHandle(forWritingTo: destination)
        defer { try? handle.close() }
        _ = try handle.seekToEnd()

        var dataBytes = 0
        var pending = Data()
        func write(_ samples: [Float]) throws {
            guard !samples.isEmpty else { return }
            var chunk = Data(count: samples.count * 2)
            chunk.withUnsafeMutableBytes { (bytes: UnsafeMutableRawBufferPointer) -> Void in
                let output = bytes.bindMemory(to: UInt16.self)
                for (index, sample) in samples.enumerated() {
                    output[index] = UInt16(bitPattern: pcm16(sample)).bigEndian
                }
            }
            pending.append(chunk)
            dataBytes += chunk.count
            if pending.count >= 1 << 20 {
                try handle.write(contentsOf: pending)
                pending.removeAll(keepingCapacity: true)
            }
        }

        var limiter: PeakLimiter?
        var channels = 0
        var sampleRate = 0.0
        var limited: [Float] = []
        try decode(asset, track: track) { samples, description in
            if limiter == nil {
                channels = Int(description.mChannelsPerFrame)
                sampleRate = description.mSampleRate
                guard channels > 0, sampleRate > 0 else { throw TaggingError.noAudio }
                limiter = PeakLimiter(channels: channels, sampleRate: sampleRate)
            }
            limited.removeAll(keepingCapacity: true)
            limiter?.process(samples, into: &limited)
            try write(limited)
        }
        guard var finalLimiter = limiter else { throw TaggingError.noAudio }
        limited.removeAll(keepingCapacity: true)
        finalLimiter.finish(into: &limited)
        try write(limited)
        guard dataBytes > 0 else { throw TaggingError.noAudio }
        try handle.write(contentsOf: pending)

        // Chunks must have an even length; the pad byte isn't counted in the chunk's own size.
        var tag = ID3Writer.tag(for: metadata)
        let tagSize = tag.count
        if tag.count % 2 == 1 {
            tag.append(0)
        }
        var id3Chunk = Data("ID3 ".utf8)
        id3Chunk.append(bigEndian32(tagSize))
        id3Chunk.append(tag)
        try handle.write(contentsOf: id3Chunk)

        let formSize = headerSize - 8 + dataBytes + id3Chunk.count
        guard formSize <= Int(UInt32.max) else { throw TaggingError.tooLong }
        try handle.seek(toOffset: 0)
        try handle.write(contentsOf: header(formSize: formSize, channels: channels, frames: dataBytes / (channels * 2), sampleRate: sampleRate, dataBytes: dataBytes))
        return finalLimiter.gainReductionDecibels
    }

    /// Calls `body` with every decoded buffer as interleaved 32-bit float samples.
    private static func decode(
        _ asset: AVAsset,
        track: AVAssetTrack,
        _ body: (UnsafeBufferPointer<Float>, AudioStreamBasicDescription) throws -> Void
    ) throws {
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVLinearPCMBitDepthKey: 32,
            AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
        ])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { throw TaggingError.exportUnavailable }
        reader.add(output)
        guard reader.startReading() else { throw reader.error ?? TaggingError.exportUnavailable }

        var scratch = Data()
        while let sampleBuffer = output.copyNextSampleBuffer() {
            if Task.isCancelled {
                reader.cancelReading()
                throw CancellationError()
            }
            guard
                let format = CMSampleBufferGetFormatDescription(sampleBuffer),
                let description = CMAudioFormatDescriptionGetStreamBasicDescription(format)?.pointee,
                let block = CMSampleBufferGetDataBuffer(sampleBuffer)
            else { continue }
            let length = CMBlockBufferGetDataLength(block)
            guard length >= MemoryLayout<Float>.size else { continue }
            if scratch.count < length {
                scratch = Data(count: length)
            }
            try scratch.withUnsafeMutableBytes { (bytes: UnsafeMutableRawBufferPointer) -> Void in
                guard CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: length, destination: bytes.baseAddress!) == kCMBlockBufferNoErr else {
                    throw TaggingError.exportFailed
                }
                let floats = bytes.bindMemory(to: Float.self)
                try body(UnsafeBufferPointer(rebasing: floats[0..<(length / MemoryLayout<Float>.size)]), description)
            }
        }
        if reader.status != .completed {
            throw reader.error ?? TaggingError.exportFailed
        }
    }

    /// Rounds a float sample to 16 bits; anything out of range is clamped rather than wrapped.
    static func pcm16(_ sample: Float) -> Int16 {
        guard sample.isFinite else { return 0 }
        let scaled = (sample * 32767).rounded()
        return Int16(Swift.max(-32768, Swift.min(32767, scaled)))
    }

    /// FORM header + COMM chunk + SSND chunk header.
    static let headerSize = 12 + 26 + 16

    static func header(formSize: Int, channels: Int, frames: Int, sampleRate: Double, dataBytes: Int) -> Data {
        var header = Data("FORM".utf8)
        header.append(bigEndian32(formSize))
        header.append(Data("AIFF".utf8))
        header.append(Data("COMM".utf8))
        header.append(bigEndian32(18))
        header.append(bigEndian16(channels))
        header.append(bigEndian32(frames))
        header.append(bigEndian16(16)) // bits per sample
        header.append(extended80(sampleRate))
        header.append(Data("SSND".utf8))
        header.append(bigEndian32(8 + dataBytes))
        header.append(bigEndian32(0)) // offset
        header.append(bigEndian32(0)) // block size
        return header
    }

    /// AIFF stores the sample rate as an 80-bit IEEE 754 extended-precision number.
    static func extended80(_ value: Double) -> Data {
        var mantissa = UInt64(max(0, value.rounded()))
        guard mantissa > 0 else { return Data(count: 10) }
        var exponent = 16383 + 63
        while mantissa & (1 << 63) == 0 {
            mantissa <<= 1
            exponent -= 1
        }
        var bytes: [UInt8] = [UInt8((exponent >> 8) & 0xFF), UInt8(exponent & 0xFF)]
        for shift in stride(from: 56, through: 0, by: -8) {
            bytes.append(UInt8((mantissa >> UInt64(shift)) & 0xFF))
        }
        return Data(bytes)
    }

    private static func bigEndian32(_ value: Int) -> Data {
        Data([UInt8((value >> 24) & 0xFF), UInt8((value >> 16) & 0xFF), UInt8((value >> 8) & 0xFF), UInt8(value & 0xFF)])
    }

    private static func bigEndian16(_ value: Int) -> Data {
        Data([UInt8((value >> 8) & 0xFF), UInt8(value & 0xFF)])
    }
}
