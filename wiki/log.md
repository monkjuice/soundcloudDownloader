# soundcloudDownloder wiki — log

Append-only history of this wiki, newest entry at the bottom. Every entry starts with `## [YYYY-MM-DD] op | Title`
(ops: `init`, `seed`, `ingest`, `query`, `lint`, `update`); see [SCHEMA.md](SCHEMA.md).

## [2026-11-27] init | Wiki created

## [2026-11-27] update | Initial app: SwiftUI SoundCloud downloader, first commit
- updated: overview.md, index.md
- created: pages/soundcloud-client.md
- created: pages/download-pipeline.md
- created: pages/download-queue-and-ui.md
- created: pages/build-with-build-script.md
- created: pages/stream-quality-ranking.md
- created: pages/soundcloud-api-quirks.md
- created: pages/swift-5-5-compatibility.md
- created: pages/build-run-test.md

## [2026-11-27] update | v1.1: AIFF output by default, quality ceiling findings, buy-page link
- created: pages/aiff-output-format.md
- updated: pages/download-pipeline.md
- updated: pages/download-queue-and-ui.md
- updated: pages/stream-quality-ranking.md
- updated: pages/soundcloud-api-quirks.md
- updated: pages/build-run-test.md
- updated: overview.md, index.md

## [2026-11-27] update | AIFF mode counts existing .opus files as already downloaded
- updated: pages/aiff-output-format.md (pitfall rewritten: `.opus` counts in both formats)
- updated: pages/download-pipeline.md (extension list; switching format no longer re-downloads `.opus` tracks)

## [2026-11-27] update | AIFF conversion decodes to float and turns loud tracks down instead of clipping
- updated: pages/aiff-output-format.md (new section on decoded peaks above full scale, web player findings, Go+ question open; summary)
- updated: pages/download-pipeline.md (two-pass float decode, gain, `pcm16`, new label text)
- updated: pages/stream-quality-ranking.md (web player plays `aac_160k` for free listeners)
- updated: pages/build-run-test.md (`hot-aac.mp4` fixture and what AIFFWriterTests asserts)
- updated: index.md (AIFF output format summary)

## [2026-11-27] update | v1.2: look-ahead peak limiter replaces the whole-track turn-down in AIFF conversion
- created: pages/peak-limiter.md (algorithm, why it never exceeds the ceiling, in-place output, release snap gotcha, release tuning)
- updated: pages/aiff-output-format.md (1.1 turn-down replaced by limiter; prototype measurements, trade-off, Flickermood; summary)
- updated: pages/download-pipeline.md (single float decode through `PeakLimiter`, new label text)
- updated: pages/build-run-test.md (`PeakLimiterTests`, renamed hot-fixture test and its bounds, Flickermood needs limiting; summary)
- updated: overview.md (version 1.2, `PeakLimiter.swift` row)
- updated: index.md (new page; AIFF output format and Build, run and test summaries)

## [2026-11-27] update | Peak limiter primed with silence so peaks in the first frames are limited
- updated: pages/peak-limiter.md (priming with `leadingFrames` of silence and why; ffmpeg-vs-AVFoundation prototype gotcha; tags)
- updated: pages/build-run-test.md (`testLimitsPeaksAtTheVeryStartAndEnd`, `testLimiterCapsWhatAVFoundationDecodes`, `decode` made internal for tests)

## [2026-11-27] update | CI annotates crashes and location-less test failures as warnings
- updated: pages/build-run-test.md (CI annotation step's new `::warning` patterns; new "Diagnosing a failed run without a GitHub login" section: logs need sign-in, job conclusions and check-run annotations don't; 2f351f7 motivation; summary)
- updated: index.md (Build, run and test summary)

## [2026-11-27] update | Cause of the 2f351f7 unit-test failure: out-of-range read in a PeakLimiterTests test
- updated: pages/build-run-test.md (cause found via 8f73b07 annotations, fixed in efdd034 with 2 s of input; a crash silences later test classes, which run alphabetically; AIFF tests confirmed the 2f351f7 limiter fix)
