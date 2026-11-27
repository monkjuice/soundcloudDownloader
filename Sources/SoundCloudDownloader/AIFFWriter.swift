import AVFoundation
import Foundation

/// Decodes a downloaded stream (AAC or MP3) to 16-bit PCM and writes it as an AIFF file with an
/// ID3 chunk for the tags. AIFF is what DJ software and every Pioneer CDJ generation read, and it
/// keeps tags and artwork (WAV tags are poorly supported). Decoding loses nothing further: the
/// file holds exactly the audio SoundCloud streamed, just uncompressed.
enum AIFFWriter {
    static func convert(audio source: URL, to destination: URL, metadata: TrackMetadata) async throws {
        let asset = AVURLAsset(url: source)
        guard let track = try await asset.loadTracks(withMediaType: .audio).first else {
            throw TaggingError.noAudio
        }
        let reader = try AVAssetReader(asset: asset)
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM,
            AVLinearPCMBitDepthKey: 16,
            AVLinearPCMIsFloatKey: false,
            AVLinearPCMIsBigEndianKey: false,
            AVLinearPCMIsNonInterleaved: false,
        ])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { throw TaggingError.exportUnavailable }
        reader.add(output)
        guard reader.startReading() else { throw reader.error ?? TaggingError.exportUnavailable }

        // The header's sizes are only known at the end; reserve its space and fill it in last.
        guard FileManager.default.createFile(atPath: destination.path, contents: Data(count: headerSize)) else {
            throw CocoaError(.fileWriteUnknown, userInfo: [NSFilePathErrorKey: destination.path])
        }
        let handle = try FileHandle(forWritingTo: destination)
        defer { try? handle.close() }
        _ = try handle.seekToEnd()

        var channels = 0
        var sampleRate = 0.0
        var dataBytes = 0
        var pending = Data()
        while let sampleBuffer = output.copyNextSampleBuffer() {
            if Task.isCancelled {
                reader.cancelReading()
                throw CancellationError()
            }
            if channels == 0,
               let format = CMSampleBufferGetFormatDescription(sampleBuffer),
               let description = CMAudioFormatDescriptionGetStreamBasicDescription(format)?.pointee {
                channels = Int(description.mChannelsPerFrame)
                sampleRate = description.mSampleRate
            }
            guard let block = CMSampleBufferGetDataBuffer(sampleBuffer) else { continue }
            let length = CMBlockBufferGetDataLength(block)
            guard length > 0 else { continue }
            var samples = Data(count: length)
            let status = samples.withUnsafeMutableBytes { (bytes: UnsafeMutableRawBufferPointer) -> OSStatus in
                CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: length, destination: bytes.baseAddress!)
            }
            guard status == kCMBlockBufferNoErr else { throw TaggingError.exportFailed }
            swapToBigEndian(&samples)
            pending.append(samples)
            dataBytes += length
            if pending.count >= 1 << 20 {
                try handle.write(contentsOf: pending)
                pending.removeAll(keepingCapacity: true)
            }
        }
        if reader.status != .completed {
            throw reader.error ?? TaggingError.exportFailed
        }
        guard channels > 0, dataBytes > 0 else { throw TaggingError.noAudio }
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

    private static func swapToBigEndian(_ samples: inout Data) {
        samples.withUnsafeMutableBytes { (bytes: UnsafeMutableRawBufferPointer) -> Void in
            let words = bytes.bindMemory(to: UInt16.self)
            for index in words.indices {
                words[index] = words[index].byteSwapped
            }
        }
    }

    private static func bigEndian32(_ value: Int) -> Data {
        Data([UInt8((value >> 24) & 0xFF), UInt8((value >> 16) & 0xFF), UInt8((value >> 8) & 0xFF), UInt8(value & 0xFF)])
    }

    private static func bigEndian16(_ value: Int) -> Data {
        Data([UInt8((value >> 8) & 0xFF), UInt8(value & 0xFF)])
    }
}
