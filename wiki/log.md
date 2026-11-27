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
