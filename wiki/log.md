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

## [2026-12-12] update | Windows version: C# / .NET 8 WinForms port in windows/
- created: pages/windows-app.md (layout, Swift-to-C# mapping, Media Foundation via COM vtables, Mp4Tags, settings, threading; keep both codebases in sync)
- created: pages/windows-port-in-csharp.md (user's choices, alternatives not chosen, consequences)
- created: pages/windows-decoders-clamp-at-full-scale.md (AAC/MP3 decoders clamp at ±1.0, measurements, clipped-samples label, possible fixes)
- updated: overview.md (two apps, sync rule, Windows tech stack and build; summary)
- updated: pages/build-run-test.md (Windows build, unit and live tests, `windows` CI job; summary)
- updated: pages/download-pipeline.md (Windows file naming and work folder rules)
- updated: pages/peak-limiter.md (exact C# port; sees no overshoots on Windows)
- updated: pages/aiff-output-format.md (Windows note; summary)
- updated: pages/download-queue-and-ui.md (link to the Windows counterparts)
- updated: index.md (three new pages; Overview, AIFF output format and Build, run and test summaries)

## [2026-12-12] update | Windows app icon
- updated: pages/windows-app.md (new "App icon" section: make-icon.ps1, checked-in AppIcon.ico, ApplicationIcon + embedded window icon)
- updated: pages/build-run-test.md (make-icon.ps1; publishing fails while the .exe runs; 61 unit tests)
- updated: pages/windows-port-in-csharp.md (the .exe now has an icon)

## [2026-12-12] update | HQ AAC 256k with the user's SoundCloud Go token
- updated: pages/stream-quality-ranking.md (Go account gets aac_256k/hq on 2 of 4 tracks, unencrypted, ~17 kHz vs ~16 kHz; web token is a 24 h JWT; no app change yet)

## [2026-12-12] update | Optional SoundCloud sign-in in both apps
- created: pages/optional-soundcloud-sign-in.md (web-player tokens, rotating refresh via secure.soundcloud.com/oauth/token marked unverified, private-window session vs access-only fallback, alternatives rejected, consequences)
- updated: pages/soundcloud-client.md (no longer anonymous-only; token only to https api-v2; 401 → renew or go on anonymously; new SoundCloudAccount section: 5-min renewal, shared renewal, sign-out guard, expired vs SignInError, storage; summary)
- updated: pages/stream-quality-ranking.md (HQ now reachable through the sign-in; HQ selector test; no end-to-end HQ download yet; summary)
- updated: pages/download-queue-and-ui.md (account bar, sign-in sheet, sign-out alert, footer; accountStatus via onChange, main queue and WeakQueueReference; summary)
- updated: pages/windows-app.md (Account.cs and SignInForm.cs mapping; Shared account, AccountText, BeginInvoke)
- updated: overview.md (no-login requirement relaxed into an optional sign-in; file table)
- updated: pages/build-run-test.md (keychain prompt after an ad-hoc rebuild; account tests and keychain-test skip; Win32 instead of UIA for modal dialogs; summary)
- updated: pages/soundcloud-api-quirks.md (signed-in aac_256k/abr_hq presets; track_authorization not needed for HQ either)
- updated: index.md (new page; four summaries)
