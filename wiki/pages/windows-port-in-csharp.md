---
title: Windows port in C# / .NET 8
type: decision
summary: The Windows version is a separate C# / .NET 8 WinForms port with full feature parity, in this repo under windows/, shipped as one self-contained .exe. Swift on Windows, Electron and a shared core were not chosen; SwiftUI and AVFoundation don't exist on Windows. Cost: two codebases to keep in sync.
tags: [windows, csharp, dotnet, winforms, port, decision]
sources: []
updated: 2026-12-12
---

# Windows port in C# / .NET 8

## Context

On 2026-12-12 the user asked for a Windows version of the macOS app. The Mac app is built on SwiftUI, AppKit and
AVFoundation, and none of them exist on Windows. The Mac requirements still apply: native feel, a double-clickable
program, no third-party dependencies ([Overview](../overview.md)).

## Decision

The user chose:

- **C# / .NET 8 with WinForms**, ported file by file from the Swift sources. Windows' own Media Foundation takes
  AVFoundation's place ([Windows app](windows-app.md)).
- **One self-contained, single-file `.exe`**: the .NET runtime is bundled, so nothing has to be installed.
- **Full feature parity** with the Mac app: same formats, tagging, peak limiter, queue and UI features.
- **Same repository, on `main`, under `windows/`**, next to the Swift code. The tests share the Mac fixtures.

## Not chosen

- **Swift on Windows**: SwiftUI, AppKit and AVFoundation don't exist there, so the UI and media code would have to be
  rewritten anyway.
- **Electron**: not native-feeling, a large runtime, and decoding audio would need a third-party library.
- **A shared core used by both apps**: it would restructure the working Mac app, which has to build with Swift 5.5
  on macOS 12.1 ([Swift 5.5 / macOS 12 compatibility](swift-5-5-compatibility.md)).

These reasons restate the user's criteria; no detailed comparison was recorded.

## Consequences

- **Two codebases**: every behaviour change in `Sources/` has to be mirrored in `windows/`, and the other way round.
  Tests exist on both sides with the same fixtures.
- The `.exe` is about 68 MB because it bundles the runtime. It is x64 only and isn't code-signed, so SmartScreen
  warns on first launch.
- Media Foundation's decoders clamp overshooting peaks, so Windows AIFFs can't match the Mac's limited output:
  [Windows decoders clamp at full scale](windows-decoders-clamp-at-full-scale.md).
- Media Foundation is missing on Windows N editions until the Media Feature Pack is installed.
- Unlike the Swift code, the Windows app builds and tests on the Windows dev machine
  ([Build, run and test](build-run-test.md#windows-app)).
