---
title: SoundCloud client
type: component
summary: Access to api-v2.soundcloud.com with the scraped public web client_id, plus the OAuth token of the optional sign-in (SoundCloudAccount), sent to api-v2 only. Resolves links, loads playlist tracks and gets signed stream URLs; holds, renews and stores the sign-in.
tags: [soundcloud, api, networking, sign-in]
sources: []
updated: 2026-12-12
---

# SoundCloud client

This page covers `actor SoundCloudClient` and `enum ClientIDScraper` in `Sources/SoundCloudDownloader/SoundCloudClient.swift`,
and the sign-in in `SoundCloudAccount.swift`. The JSON models live in `Models.swift` and link normalization in `LinkParser.swift`.

## Anonymous unless signed in

The user ruled out the official API ("just stream and download"). So the client talks to `api-v2.soundcloud.com`
the way soundcloud.com's web player does: no registered key, only the public web `client_id`. At first there was no
login either. Since 2026-12-12 an optional sign-in adds the web player's own OAuth token
([Optional SoundCloud sign-in](optional-soundcloud-sign-in.md)), which unlocks HQ streams. Signed out, the app gets
the free streams ([Stream quality ranking](stream-quality-ranking.md)). Original files are never downloaded.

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
- The token goes only to URLs where `sendsSignIn(to:)` (C#: `SendsSignInTo`) holds: `https` on the api-v2 host.
  Media CDNs and short links never get it. On Windows, `Net.GetAsync` takes the `Authorization` value as a
  parameter. `HttpClient` doesn't forward that header across redirects.
- A 401 or 403 first triggers the client-id re-scrape. If the API still answers 401 and a token was sent,
  `account.rejected` renews it, or returns nil and the request goes on anonymously.

## Endpoints

| Method | Endpoint | Notes |
|---|---|---|
| `resolve(_:)` | `/resolve?url=` | `kind` `track` returns a track; `playlist` and `system-playlist` return a playlist; any other kind returns `.unsupported(kind:)` |
| `tracks(in:)` | `/tracks?ids=` | Only for stub entries (`media == nil`), 50 ids per request. Private playlists also send `playlistId` and `playlistSecretToken`. A track that doesn't come back gets `PlaylistEntry.track == nil` |
| `streamURL(for:)` | the transcoding `url` | Returns JSON `{url}`: a signed media URL that expires soon |
| `expandShortLink(_:)` | `on.soundcloud.com/…` | Follows the redirect, then runs `LinkParser.normalize` on the result |

## Sign-in (`SoundCloudAccount`)

- `actor SoundCloudAccount` (C#: `SoundCloudAccount` in `windows/SoundCloudDownloader/Account.cs`) holds the tokens.
  Its states are signed out, signed in and expired. It reports changes off the UI thread (`onChange`, C# `Changed`).
- `accessToken(clientID:)` renews the token 5 minutes before the JWT's `exp`. Concurrent downloads share one
  renewal: a shared `renewalTask` on the Mac, a `SemaphoreSlim` on Windows. A renewal that finishes after Sign Out
  or after a new sign-in doesn't overwrite it, because the tokens are compared with the snapshot it started from.
  `SigningOutDuringARenewalStaysSignedOut` tests this.
- If the renewal is answered 400, 401 or 403 (OAuth's `invalid_grant`), the state becomes **expired**: free streams,
  with the username kept for the message. An access-only sign-in expires the same way when its JWT runs out. Any
  other status throws `SignInError` (C#: `SignInException`), which fails the track: Retry Failed works, and the app
  doesn't quietly download the free stream instead.
- Storage:
  - Mac: `KeychainAccountStore`, behind the `AccountStoring` protocol, keeps a generic password in the login
    keychain, service "SoundCloud Downloader sign-in", account "soundcloud.com".
  - Windows: `AccountStore` keeps a DPAPI (CurrentUser) file, `%LOCALAPPDATA%\SoundCloud Downloader\account.dat`.

  Unreadable data means signed out. A save that fails during sign-in becomes a warning in the dialog. During a
  renewal it is only logged.
- Tests (`SoundCloudAccountTests.swift`, `AccountTests.cs`) inject a fake `send` and `clock`.

Links must be normalized before they are resolved: [SoundCloud API quirks](soundcloud-api-quirks.md).
[Download queue and UI](download-queue-and-ui.md) calls resolve; the [Download pipeline](download-pipeline.md) calls
`streamURL`.
