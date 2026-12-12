---
title: SoundCloud API quirks
type: gotcha
summary: api-v2 behaviour the code depends on. Resolve needs strictly normalized URLs, playlists embed only 5 full tracks, private transcoding URLs are already signed, tracks offer only a few presets (abr_sq answers 404), and purchase_url is untrusted.
tags: [soundcloud, api]
sources: []
updated: 2026-12-12
---

# SoundCloud API quirks

These were observed live against api-v2.soundcloud.com on 2026-11-27. SoundCloud changes them without notice. When
something breaks, check again with the live tests ([Build, run and test](build-run-test.md)).

- **Resolve is strict.** `/resolve?url=` returns 404 for `www.` and `m.` hosts, trailing slashes and query strings
  (`?si=…`, `?utm_…`). `LinkParser.normalize` rewrites every link to `https://soundcloud.com/<path>`, with no
  query, fragment or trailing slash. Keep the secret token of a private link (`/artist/track/s-xxxx`): it is a path
  component, not a query parameter.
- **Encode the `url` parameter strictly.** `URLComponents` leaves `&`, `+` and `/` unescaped in query values, which
  corrupts the resolve parameter. `Net.appendingQuery` percent-encodes every character except the unreserved ones.
- **Playlists embed only the first 5 tracks in full.** The others are stubs `{id, kind, monetization_model,
  policy}` with no `media`, so the client fetches them through `/tracks?ids=` ([SoundCloud client](soundcloud-client.md)).
  For private playlists, that request needs `playlistId` and `playlistSecretToken` as well.
- **Private tracks' transcoding URLs already contain `?secret_token=`.** Add `client_id` by merging query
  parameters (`Net.appendingQuery`). Appending `?client_id=…` produces a broken URL.
- **Presets on offer.** Current tracks mostly offer only `aac_160k`, `aac_96k` and `abr_sq`. `aac_160k` is HLS fMP4:
  an `EXT-X-MAP` `init.mp4` plus `data*.m4s` segments, AAC-LC 44.1 kHz stereo, lowpassed at about 16 kHz (the
  free-stream ceiling, see [Stream quality ranking](stream-quality-ranking.md)). Older tracks offer `mp3_0_0` as
  both HLS and progressive. Only when signed in with a subscriber account do some tracks also list `aac_256k`
  (`quality: "hq"`) and `abr_hq` (seen December 2026; [Optional SoundCloud sign-in](optional-soundcloud-sign-in.md)).
- **`abr_sq` is broken.** Its stream URL request answered 404 (checked on
  `https://soundcloud.com/tetevide-tv/premiere-drumheller-xerox`), which confirms skipping `abr_*`.
- **`purchase_url` is uploader-controlled.** It is the track's Buy / Free download link (Bandcamp, Hypeddit, …),
  any string the uploader typed. `SCTrack.purchasePageURL` accepts only `http`/`https` before the UI opens it.
- **`track_authorization` isn't needed.** The web player sends it, but the stream URL request works without it,
  also for the signed-in HQ stream.
- **`system-playlist` ids are strings.** `SCPlaylist` decodes `id` with `try?`, so for these playlists it is `nil`.
- **Fields are omitted freely.** All model fields are optional and decoded with `.convertFromSnakeCase`.
- **Short links.** `on.soundcloud.com` share links are expanded by following their redirect before they are
  resolved.
