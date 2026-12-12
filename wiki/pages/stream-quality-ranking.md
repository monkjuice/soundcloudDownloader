---
title: Stream quality ranking
type: decision
summary: StreamSelector ranks SoundCloud streams by kbps × codec weight and prefers progressive over HLS on ties. It skips abr, preview and DRM streams and never re-encodes lossily. Signed out, the free AAC 160k stream (lowpassed at ~16 kHz) is the ceiling. With the optional sign-in, HQ AAC 256k ranks first where the account and the track have it. Original files aren't downloaded.
tags: [quality, streams, audio, sign-in]
sources: []
updated: 2026-12-12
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
- **No lossy re-encoding.** As streamed, the file contains exactly the stream; AAC is only remuxed to `.m4a`
  ([Download pipeline](download-pipeline.md)). The default AIFF output decodes it to PCM, which loses nothing
  more ([AIFF output format](aiff-output-format.md)). Neither can add quality back.
- When no stream is usable, `unavailableReason` gives the user the cause: blocked in their country, Go+ preview
  only, DRM, or no stream at all.

## The quality ceiling

Checked on 2026-11-27 after the user reported "download quality is bad". The test track offered only `aac_160k`,
`aac_96k` and `abr_sq`. Its AAC 160k stream is AAC-LC, 44.1 kHz stereo, 160 kbps, with a brick-wall lowpass at
about 16 kHz (spectrogram: about -63 dB above 17 kHz, -71 dB above 18 kHz). That is SoundCloud's free-stream
limit, not an app bug. Free download sites serve the same audio; a "320 kbps MP3" of it is a re-encode. Don't try
to "fix" quality in the app: no stream or conversion can beat this anonymously.

The soundcloud.com web player plays the same stream for free listeners: its `getUrl` (player bundle, checked
2026-11-27) keeps the transcodings of allowed quality (`SQ`, plus `HQ` for Go+) and plays the first, i.e.
`aac_160k`. A remaining quality gap against the browser was 16-bit clipping in the AIFF output, now fixed
([AIFF output format](aiff-output-format.md)). A subscriber hears HQ AAC 256k instead where it exists; the user's Go
account gets it (below).

Better sources:

- **HQ AAC 256k**: needs a paid subscriber login, which the app supports since 2026-12-12
  ([Optional SoundCloud sign-in](optional-soundcloud-sign-in.md)). SoundCloud documents it as Go+ only, but on 2026-12-12 the user's
  plain **Go** account (Go+ isn't sold in their region) got it. With that account's web token, `/tracks?ids=` listed
  extra `aac_256k` / `abr_hq` HLS transcodings with `quality: "hq"` for 2 of 4 liked tracks. Both were `policy:
  MONETIZE`; an MP3-only upload and an unmonetized cover had none. The stream address resolved with the token and
  without `track_authorization`. The stream is unencrypted fMP4 HLS at about 258 kbps (aac_160k: about 162). On both
  tracks it holds content up to about 17 kHz instead of 16 kHz and is identical below. `StreamSelector` needed no
  change: it already ranked `hq` first and skips `abr_hq`. A test with both presets exists on both platforms. No
  end-to-end HQ download through the app had been done as of 2026-12-12.
- **Original-file downloads** (`/tracks/{id}/download`): return 401 without a login. The app doesn't use this
  endpoint, even when signed in.
- **The uploader's buy / free-download link** (`purchase_url`, e.g. Bandcamp): an external page, so the app only
  links to it from the track row ([Download queue and UI](download-queue-and-ui.md)).

The web tokens and how the app renews them: [Optional SoundCloud sign-in](optional-soundcloud-sign-in.md). For
which presets tracks actually offer, see [SoundCloud API quirks](soundcloud-api-quirks.md).
