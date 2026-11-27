---
title: SoundCloud client
type: component
summary: Anonymous access to api-v2.soundcloud.com with the scraped public web client_id; resolves links, loads playlist tracks and gets signed stream URLs.
tags: [soundcloud, api, networking]
sources: []
updated: 2026-11-27
---

# SoundCloud client

This page covers `actor SoundCloudClient` and `enum ClientIDScraper` in `Sources/SoundCloudDownloader/SoundCloudClient.swift`.
The JSON models live in `Models.swift` and link normalization in `LinkParser.swift`.

## Why anonymous

The user ruled out the official API and any login ("just stream and download"). The client therefore talks to
`api-v2.soundcloud.com` the same way soundcloud.com's web player does: no account, no registered key, only the
public web `client_id`. As a result, Go+ HQ and original files can't be downloaded
([Stream quality ranking](stream-quality-ranking.md)).

## client_id

- `ClientIDScraper.fetch` loads `https://soundcloud.com/`. It collects the `<script src>` URLs on `*.sndcdn.com`
  (in practice `a-v2.sndcdn.com`) and scans them in reverse order, because the newest bundles are listed last. It
  looks for `client_id\s*:\s*"([0-9a-zA-Z]{32})"`, with `client_id=([0-9a-zA-Z]{32})` as a fallback.
- All requests send a Safari `User-Agent` (`Net.userAgent`) so that soundcloud.com serves its normal page.
- The id is cached in `UserDefaults` under the key `SoundCloudWebClientID`. SoundCloud rotates it, so the first
  401/403 a request gets triggers one re-scrape. Concurrent callers share a single scrape (`clientIDTask`).

## Requests (`apiData`)

- `client_id` and any other parameters are merged into the URL's existing query with `Net.appendingQuery`, which
  percent-encodes values strictly.
- 429: the API allows roughly 600 requests per 10 minutes. The client waits 20 s, 40 s and 60 s, then fails with
  `SCError.http(429)`.
- Any other non-2xx status throws `SCError.http(status)`. Its `errorDescription` is the text the user sees.

## Endpoints

| Method | Endpoint | Notes |
|---|---|---|
| `resolve(_:)` | `/resolve?url=` | `kind` `track` returns a track; `playlist` and `system-playlist` return a playlist; any other kind returns `.unsupported(kind:)` |
| `tracks(in:)` | `/tracks?ids=` | Only for stub entries (`media == nil`), 50 ids per request. Private playlists also send `playlistId` and `playlistSecretToken`. A track that doesn't come back gets `PlaylistEntry.track == nil` |
| `streamURL(for:)` | the transcoding `url` | Returns JSON `{url}`: a signed media URL that expires soon |
| `expandShortLink(_:)` | `on.soundcloud.com/…` | Follows the redirect, then runs `LinkParser.normalize` on the result |

Links must be normalized before they are resolved: [SoundCloud API quirks](soundcloud-api-quirks.md).
[Download queue and UI](download-queue-and-ui.md) calls resolve; the [Download pipeline](download-pipeline.md) calls
`streamURL`.
