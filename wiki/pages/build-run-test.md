---
title: Build, run and test
type: guide
summary: How to build the Mac app with build.sh and the Windows .exe with build.ps1, and run the unit and live tests of both (AIFF conversion, the peak limiter, the sign-in). Covers what the two CI jobs produce, how to diagnose a failed CI run from its annotations without a GitHub login, the keychain prompt after a rebuild, and scripting the Windows app's modal dialogs. Also the LF and exec-bit requirements for build.sh.
tags: [build, test, ci, windows]
sources: []
updated: 2026-12-12
---

# Build, run and test

## Build

- Run `xcode-select --install` once to get the Command Line Tools; Xcode itself isn't needed. If `swiftc` is
  missing, `build.sh` stops and prints this hint.
- `bash build.sh` builds `build/SoundCloud Downloader.app` for this Mac's architecture. `./build.sh --universal`
  builds for arm64 and x86_64.
- Double-click the app or drag it to Applications. An app built locally opens without a Gatekeeper prompt.
- The app is ad-hoc signed, so the ACL of its keychain item (the saved SoundCloud sign-in) is tied to that build.
  After every rebuild, macOS asks once for access to it. Answer "Always Allow".
- What the script does and why: [Build with build.sh](build-with-build-script.md).

## Test

- `swift test` runs the unit tests in `Tests/SoundCloudDownloaderTests/`: link parsing, stream selection, HLS
  parsing, tagging, AIFF writing, peak limiting and miscellaneous helpers. Fixtures are `hls-fmp4-sample.mp4`,
  `sine-untagged.mp3` and `hot-aac.mp4` (1 s near-full-scale square wave in fragmented AAC that decodes to about
  +3.8 dBFS). XCTest is required, so this needs full Xcode, not only the Command Line Tools.
  - `AIFFWriterTests` converts the fixtures and checks the result by reading it back with AVFoundation (duration,
    16-bit 44.1 kHz stereo PCM, ID3 title/artist/artwork) and by checking bytes (FORM size, even length). Its
    MP3 case uses metadata chosen to make an odd-length ID3 tag, so the pad byte is exercised.
    `testLimitsOvershootingPeaksInsteadOfClipping`: `hot-aac.mp4` must report a reduction below -0.5 dB, and its
    loudest sample must fall between 32000 and 32734, just under full scale and off the rails. The quiet fixture
    must report 0. `testLimiterCapsWhatAVFoundationDecodes` runs AVFoundation's decode of `hot-aac.mp4` through
    the limiter and, on failure, reports the offending sample, its input frame and the decoder's buffer formats;
    `AIFFWriter.decode(_:track:_:)` is internal rather than private for this test.
  - `PeakLimiterTests` uses synthetic stereo. Audio that fits must pass through unchanged, including inputs shorter
    than the look-ahead. A spike must be limited at its own position, with both channels getting the same gain
    and the audio before the look-ahead untouched, and the gain must recover within 1 s. Sparse overshoots must
    cost under 1 dB of RMS, where a whole-track turn-down would cost over 2 dB. Chunked processing must equal
    processing everything at once. `testLimitsPeaksAtTheVeryStartAndEnd` puts peaks on frame 0, frame 15 and the
    last sample, the edges where the moving average could miss them ([Peak limiter](peak-limiter.md)).
  - `SoundCloudAccountTests` fakes the network and the clock. It covers token parsing, renewal and rotation, the
    fallback to free streams, sign-out during a renewal, and sending the token to api-v2 only
    ([SoundCloud client](soundcloud-client.md#sign-in-soundcloudaccount)). `testKeepsTheSignInInTheKeychain` skips
    when no keychain is available (`errSecInteractionNotAllowed`, `errSecNotAvailable`, `errSecNoSuchKeychain`).
- `SC_LIVE_TESTS=1 swift test --filter LiveSoundCloudTests` runs end-to-end tests against soundcloud.com:
  - a public AAC track (Flickermood), saved once as streamed (`.m4a`) and once as AIFF. Its AIFF needs
    limiting: under 1.1 its `LIVE:` line reported `-1.4 dB`;
  - a private MP3 track with an `s-` token;
  - a playlist with more than 5 tracks.

  These tests are skipped unless the variable is set. They print `LIVE:` lines with the file name, format, size
  and duration.
- `open Package.swift` opens the code in Xcode.

## Windows app

The [Windows app](windows-app.md) builds and tests on Windows itself. It needs the .NET 8 SDK; `build.ps1` stops
with a hint if `dotnet` is missing.

- **Build**: `powershell -ExecutionPolicy Bypass -File windows\build.ps1` runs `dotnet publish` for `win-x64`,
  self-contained, single-file, compressed, without debug symbols. Result: `build\windows\SoundCloud Downloader.exe`,
  about 68 MB, for 64-bit Windows 10/11, with no .NET install needed. While that `.exe` is running, publishing fails
  with "The process cannot access the file … because it is being used by another process": close the app first, or
  move the running `.exe` to another folder on the same drive (Windows allows that), then build.
- **Icon**: `powershell -ExecutionPolicy Bypass -File windows\make-icon.ps1` redraws
  `windows\SoundCloudDownloader\AppIcon.ico`. Only needed after changing the drawing; see [Windows app](windows-app.md#app-icon).
- **Unit tests**: `dotnet test windows\SoundCloudDownloader.sln --filter "TestCategory!=Live"` (75 pass on
  2026-12-12, including `AccountTests` for the sign-in; the 4 live tests are skipped). They mirror the Swift test classes and use the same fixtures, linked from
  `Tests/SoundCloudDownloaderTests/Fixtures/`. `LimiterCapsWhatMediaFoundationDecodes` is the counterpart of
  `testLimiterCapsWhatAVFoundationDecodes`. `LimitsOrReportsOvershootingPeaks` accepts limited or reported-as-clipped
  peaks ([Windows decoders clamp at full scale](windows-decoders-clamp-at-full-scale.md)).
- **Live tests**: set `SC_LIVE_TESTS=1`, then run `dotnet test windows\SoundCloudDownloader.sln --filter
  "TestCategory=Live"`. Without the variable they end as Inconclusive. The four tests mirror the Swift ones
  (Flickermood as `.m4a` and as AIFF, a private MP3, a playlist with more than 5 tracks) and print `LIVE:` lines.
  The `.m4a` title is read back through the Windows shell's properties, the way Explorer reads it.
- Checked on 2026-12-12: all unit and live tests passed, and the built `.exe` saved 10 tracks as AIFF through the
  UI (Flickermood, a private track and an 8-track playlist).
- **Driving the UI from a script** (screenshots): UI Automation's Invoke on a button that opens a WinForms modal
  dialog (Sign In…) blocks until the dialog closes, and further UIA calls into that process time out. Use Win32
  instead: `EnumWindows`/`EnumChildWindows`, `PostMessage` with `BM_CLICK`, and `WM_SETTEXT`. In PowerShell, pass
  `[NullString]::Value` for a null string argument, because `$null` becomes `""`.

## CI (`.github/workflows/build.yml`)

The workflow runs on every push, pull request and manual trigger. It has two independent jobs, `build` (the Mac
app) and `windows`. The `build` job runs on `macos-latest`:

1. `swift test`.
2. `./build.sh --universal`.
3. The live tests, with `continue-on-error`: their results are informative and don't fail the run.
4. A step that always runs and turns the lines of `test.log`, `build.log` and `live.log` into annotations:
   - compiler errors and test assertion failures (`file:line[:col]: error:`) become `::error`;
   - crash and failure lines with no usable location become `::warning`: `Fatal error`, errors thrown out of a
     test (XCTest reports them at `<unknown>:0: error`), `' failed (` test-case lines, `with N failures` and
     `signal code`;
   - `LIVE:` lines become `::notice`.
5. The app is zipped with `ditto` and uploaded as the `SoundCloud-Downloader` artifact.

The artifact isn't notarized, so its first launch needs right-click → Open.

### `windows` job

It runs on `windows-latest`, with bash as the shell, after `actions/setup-dotnet` (8.0.x):

1. The unit tests (`--filter "TestCategory!=Live"`).
2. `pwsh -File windows/build.ps1`.
3. The live tests, with `continue-on-error` and the console logger at detailed verbosity, so that the `LIVE:` lines
   reach the log.
4. An annotation step that always runs. It strips CRs and turns backslashes into slashes first. MSBuild errors
   (`…/windows/File.cs(line,col): error CS…`) become `::error`; `Failed <test>` lines with the next two lines, and
   aborted test runs (a crash), become `::warning`; `LIVE:` lines become `::notice`.
5. The `.exe` is uploaded as the `SoundCloud-Downloader-Windows` artifact (GitHub delivers it zipped).

The job's shape is as of 2026-12-12, from `.github/workflows/build.yml`.

### Diagnosing a failed run without a GitHub login

The Windows dev machine can't build or test Swift, so CI is the only place the Swift tests run. Job logs need a
signed-in account: the API answers 403 to anonymous requests. Two things are readable anonymously for this public
repo, so diagnose failures with them:

- step names and conclusions: `GET /repos/{owner}/{repo}/actions/jobs/{job_id}`;
- check-run annotations (the job id is also its check-run id): `GET /repos/{owner}/{repo}/check-runs/{job_id}/annotations`.

So a failure is only visible if the annotation step turns it into an annotation. When a new failure type gets past
the patterns, extend the `grep` in that step.

The `::warning` patterns were added after the run for commit `2f351f7` failed in "Unit tests" with no annotation at
all. With them, the run for `8f73b07` showed the cause: `Swift/ContiguousArrayBuffer.swift:692: Fatal error: Index
out of range` and xctest "exited with unexpected signal code 5".
`testLimitsASpikeWhereItIsAndLeavesEarlierAudioAlone` checked the output 1 s after its spike, but its input was only
0.45 s long; commit `efdd034` gave it 2 s of audio. The crash had been there since `5cfc817`, where only an AIFF
assertion failure was annotated.

**A crash ends the whole test process**, so test classes that would have run after it report nothing at all.
XCTest runs classes alphabetically (`AIFFWriterTests` first, `PeakLimiterTests` near the end), so "no failures" only
counts for classes that ran before the crash. In `8f73b07` the AIFF tests ran before it and passed, which confirmed
the start-of-track limiter fix (`2f351f7`) on AVFoundation's decode.

## Line endings and the exec bit

- `.gitattributes` forces LF (`* text=auto eol=lf`; `*.mp3` and `*.mp4` are binary). A `build.sh` with CRLF
  endings, as a Windows checkout would produce, fails in bash.
- `build.sh` has the exec bit set in git, and CI depends on it because it runs `./build.sh`. When editing from
  Windows, keep it: `git update-index --chmod=+x build.sh`.
