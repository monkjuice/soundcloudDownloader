---
title: Optional SoundCloud sign-in
type: decision
summary: Since 2026-12-12 both apps can optionally sign in with soundcloud.com's own web-player tokens, pasted by the user. A refresh token from a private-window session renews itself; an oauth_token alone works for 24 h. Signed in, the apps get HQ AAC 256k. This reverses the earlier no-login stance. The renewal endpoint is still unverified. An embedded login, reading the browser's cookies and sharing the browser's refresh token were rejected.
tags: [sign-in, oauth, soundcloud, quality, decision, windows]
sources: []
updated: 2026-12-12
---

# Optional SoundCloud sign-in

## Context

At first both apps were anonymous, because the user had ruled out any login ([SoundCloud client](soundcloud-client.md)).
Then on 2026-12-12 a SoundCloud Go account's web token made api-v2 list HQ AAC 256k streams
([Stream quality ranking](stream-quality-ranking.md#the-quality-ceiling)). The user chose "paste both tokens,
auto-renew", for Windows and Mac. Signed out, both apps work as before.

## soundcloud.com's tokens

Both are cookies of the soundcloud.com web player (checked December 2026):

- `oauth_token` is a JWT access token valid for 24 h, with the claims `exp` and `client_id`. It is sent as
  `Authorization: OAuth <jwt>`.
- `oauth_refresh_token` is httpOnly and lasts about 182 days.
- Renewal is `POST https://secure.soundcloud.com/oauth/token`. The form has `client_id` (the JWT's `client_id` claim,
  else the scraped web client id), `grant_type=refresh_token` and `refresh_token`. The reply holds `access_token`
  and a **new** `refresh_token`. **The tokens rotate**: the old refresh token is spent.
- **Unverified:** this endpoint was inferred from the web player and from OAuth conventions. It hasn't been tried
  against SoundCloud yet, because no private-window sign-in was possible at the time. If renewal fails in real use,
  suspect it first.

## Decision

The user pastes the cookie values into the Sign In… dialog (`SignInForm.cs`, `SignInView.swift`):

- **Main path: the refresh token of a private-window session.** The app renews it at once, which checks it and
  gives the app tokens of its own. After that it renews them by itself. The user closes the private window without
  signing out.
- **Fallback: `oauth_token` alone**, from the everyday browser, checked with `/me`. This is safe to share with the
  browser and needs no private window. It works until the JWT expires, and the window shows "until ddd HH:mm".

## Alternatives rejected

- An embedded browser login, and reading the browser's cookie store: the user chose pasting the tokens instead.
- Pasting the everyday browser's refresh token: because of rotation, the first of the app and the browser to renew
  spends the token the other one holds. One of them would be signed out at the next renewal.

## Consequences

- A renewed pair is saved at once. The renewal request can't be cancelled by Stop or by closing the dialog, because
  dropping the reply would lose the only valid refresh token.
- The token goes only to `https://api-v2.soundcloud.com` and the token endpoint, never to media CDNs.
- A sign-in that stops working falls back to the free streams. It doesn't block downloads. Behaviour and storage:
  [SoundCloud client](soundcloud-client.md#sign-in-soundcloudaccount).
- Mac: rebuilding asks once for keychain access ([Build, run and test](build-run-test.md#build)).
- Not done yet (2026-12-12): an end-to-end HQ download through the app, and a real renewal.
