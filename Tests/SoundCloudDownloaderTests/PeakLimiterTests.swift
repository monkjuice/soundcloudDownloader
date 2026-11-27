import XCTest
@testable import SoundCloudDownloader

final class PeakLimiterTests: XCTestCase {
    private let sampleRate = 44100.0

    /// Runs interleaved stereo samples through a limiter, `chunk` samples at a time.
    private func limit(_ input: [Float], chunk: Int? = nil) -> (output: [Float], reductionDecibels: Double) {
        var limiter = PeakLimiter(channels: 2, sampleRate: sampleRate)
        var output: [Float] = []
        let size = chunk ?? input.count
        var start = 0
        while start < input.count {
            let end = min(start + size, input.count)
            input[start..<end].withUnsafeBufferPointer { limiter.process($0, into: &output) }
            start = end
        }
        limiter.finish(into: &output)
        return (output, limiter.gainReductionDecibels)
    }

    /// A steady tone at -6 dBFS: loud, but every sample fits.
    private func tone(frames: Int) -> [Float] {
        var samples: [Float] = []
        for frame in 0..<frames {
            let value = Float(0.5 * sin(2 * Double.pi * 100 * Double(frame) / sampleRate))
            samples.append(value)
            samples.append(value)
        }
        return samples
    }

    func testPassesAudioThatFitsThroughUnchanged() {
        let input = tone(frames: 5000)
        let result = limit(input)
        XCTAssertEqual(result.output, input)
        XCTAssertEqual(result.reductionDecibels, 0)
    }

    func testKeepsEveryFrameInPlaceEvenForTinyInputs() {
        let input: [Float] = [0.1, -0.1, 0.2, -0.2, 0.3, -0.3]
        XCTAssertEqual(limit(input).output, input)
    }

    func testLimitsASpikeWhereItIsAndLeavesEarlierAudioAlone() {
        // Two seconds, so there is audio "a second later" to check the release against.
        var input = tone(frames: Int(sampleRate) * 2)
        let spike = 10000
        input[spike * 2] = 2.0 // +6 dBFS, left channel only
        let result = limit(input)

        XCTAssertEqual(result.output.count, input.count)
        let loudest = result.output.map { abs($0) }.max() ?? 0
        XCTAssertLessThanOrEqual(loudest, 0.999 + 1e-6)
        // The spike is still the loudest moment, at the same position: nothing was shifted.
        XCTAssertEqual(result.output.firstIndex(of: loudest), spike * 2)
        // Both channels are turned down together, so the stereo image doesn't move.
        XCTAssertEqual(result.output[spike * 2 + 1], input[spike * 2 + 1] * (result.output[spike * 2] / 2.0), accuracy: 1e-4)
        // Well before the spike's look-ahead window, the audio is untouched.
        XCTAssertEqual(Array(result.output[0..<(spike - 200) * 2]), Array(input[0..<(spike - 200) * 2]))
        // A second later the gain has recovered.
        let later = (spike + Int(sampleRate)) * 2
        XCTAssertEqual(result.output[later], input[later], accuracy: 1e-4)
        XCTAssertEqual(result.reductionDecibels, 20 * log10(0.999 / 2.0), accuracy: 0.05)
    }

    /// Peaks within the look-ahead of the start or end are where the smoothing has the least
    /// history; the first version let a peak on frame 0 through almost unlimited.
    func testLimitsPeaksAtTheVeryStartAndEnd() {
        var input = tone(frames: 3000)
        input[0] = 2.0
        input[15] = -1.8
        input[input.count - 1] = 1.7
        let result = limit(input)
        XCTAssertEqual(result.output.count, input.count)
        XCTAssertLessThanOrEqual(result.output.map { abs($0) }.max() ?? 0, 0.999 + 1e-6)
        XCTAssertEqual(result.output[0], 0.999, accuracy: 1e-4)
    }

    func testKeepsTheOverallLevelWhenOnlyAFewPeaksOvershoot() {
        // Short overshoots twice a second, like kick drums on a loud master.
        var input = tone(frames: Int(sampleRate) * 4)
        for beat in stride(from: 1000, to: input.count / 2, by: Int(sampleRate / 2)) {
            for frame in beat..<(beat + 20) {
                input[frame * 2] *= 2.6
                input[frame * 2 + 1] *= 2.6
            }
        }
        let result = limit(input)

        func rms(_ samples: [Float]) -> Double {
            sqrt(samples.reduce(0) { $0 + Double($1) * Double($1) } / Double(samples.count))
        }
        let levelChange = 20 * log10(rms(result.output) / rms(input))
        let peak = Double(input.map { abs($0) }.max() ?? 1)
        let turnDown = 20 * log10(0.999 / peak)
        XCTAssertLessThan(result.output.map { abs($0) }.max() ?? 0, 0.999 + 1e-6)
        XCTAssertGreaterThan(levelChange, -1.0, "limiting a few peaks must not make the track much quieter")
        XCTAssertLessThan(turnDown, -2.0, "sanity check: turning the whole track down would have cost more")
    }

    func testProcessingInChunksGivesTheSameResultAsAllAtOnce() {
        var input = tone(frames: 8000)
        input[6001] = -1.7
        input[9000] = 1.3
        // Decoded buffers always hold whole frames; any whole-frame split must give identical audio.
        XCTAssertEqual(limit(input, chunk: 37 * 2).output, limit(input).output)
        XCTAssertEqual(limit(input, chunk: 2).output, limit(input).output)
    }
}
