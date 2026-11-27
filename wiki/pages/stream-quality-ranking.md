---
title: Stream quality ranking
type: decision
summary: StreamSelector ranks SoundCloud streams by kbps × codec weight and prefers progressive over HLS on ties. It skips abr, preview and DRM streams and never re-encodes. Original and Go+ quality need a login, so they are not used.
tags: [quality, streams, audio]
sources: []
updated: 2026-11-27
---

# Stream quality ranking

The code is `Sources/SoundCloudDownloader/StreamSelector.swift`. SoundCloud's API calls each available stream a
transcoding.

## Decision

- **Score** = `kbps × codec weight × 10`, plus 1 for a progressive (single-file) stream, so progressive beats HLS
  when the quality is equal. The weights (`AudioCodec.qualityWeight`) are AAC 125, MP3 100 and Opus 150.
- **kbps** comes from the preset name (`aac_160k` gives 160). Presets without a number use fixed values: MP3 128,
  Opus 64, and AAC 256 when `quality == "hq"`, otherwise 128.
- **Codec** comes from `mimeType`, or from the preset prefix if the MIME type doesn't say.
- **Resulting order** for the streams SoundCloud actually serves: AAC 160 (20 000) > MP3 128 (12 800) > AAC 96
  (12 000) > Opus 64 (9 600). In practice Opus comes last, which suits a Mac: Apple's apps can't play `.opus`.
- **Skipped streams:**
  - `abr_*` presets, which are adaptive master playlists (yt-dlp skips them too);
  - snipped 30-second previews (`snipped`, or a URL containing `/preview/`);
  - DRM streams (`ctr-` or `cbc-` protocols, `encrypted-hls`).
- **No re-encoding.** The saved file contains exactly the stream; AAC is only remuxed to `.m4a`
  ([Download pipeline](download-pipeline.md)). Converting can't add quality back.
- When no stream is usable, `unavailableReason` gives the user the cause: blocked in their country, Go+ preview
  only, DRM, or no stream at all.

## Rejected

- **Original-file downloads** (`/tracks/{id}/download`): they return 401 without a login.
- **Go+ HQ AAC 256k**: needs a subscriber login.

Both conflict with the no-login requirement ([SoundCloud client](soundcloud-client.md)). For which presets tracks
actually offer, see [SoundCloud API quirks](soundcloud-api-quirks.md).
