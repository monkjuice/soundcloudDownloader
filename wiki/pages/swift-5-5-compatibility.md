---
title: Swift 5.5 / macOS 12 compatibility
type: convention
summary: The code must compile with Swift 5.5/5.6 and the macOS 12 SDK, because Xcode/CLT 13.x is the newest toolchain on macOS 12.1. CI catches newer APIs but not newer Swift syntax.
tags: [swift, compatibility, ci]
sources: []
updated: 2026-11-27
---

# Swift 5.5 / macOS 12 compatibility

## Why

The target Mac runs macOS 12.1. The newest toolchain that runs there is Xcode / Command Line Tools 13.x, which
means Swift 5.5 or 5.6. The app is built on that Mac with `build.sh`
([Build with build.sh](build-with-build-script.md)), so code that needs a newer compiler won't build for the user.

## Rules

- **No `if let x {` or `guard let x else` shorthand** (Swift 5.7). Write `if let x = x {`.
- **No Swift `Regex` or regex literals** (macOS 13, Swift 5.7). Use `TextMatch` (`TextMatch.swift`), a set of
  `NSRegularExpression` helpers.
- **Annotate multi-statement closures passed to generic functions**, because Swift 5.5 can't infer their types.
  Examples from the code:
  - `map { entry -> TrackItem in … }`
  - `let task: Task<Void, Never> = Task { … }`
  - `withTaskGroup(of: Void.self, returning: Void.self)`
  - `compactMap { (match: NSTextCheckingResult) -> String? in … }`
- **No APIs newer than macOS 12.** The deployment target is 12.0.
- **Main-actor isolation** follows the threading convention in [Download queue and UI](download-queue-and-ui.md).

## CI caveat

CI (`macos-latest`) builds with a newer Xcode against the 12.0 deployment target. It flags macOS 13+ APIs as
availability errors. It does **not** flag newer Swift syntax, because the newer compiler accepts it. Checking for
the syntax rules above has to be done in review.
