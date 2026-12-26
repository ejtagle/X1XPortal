# Streaming portals — status snapshot

(Working notes are in FINDINGS.md; this is the short "what works" table.
Updated through round 57, 2026-12-26.)

| plugin | assembly | state |
|---|---|---|
| Prime Video | `X1XPortal.Providers.PrimeVideo` | QR login live; search/details/recommended live; authenticated playback-resource layer + DASH-CDM proxy implemented (needs account to verify end-to-end) |
| Disney+ | `X1XPortal.Providers.DisneyPlus` | feed (60 hits), real search (series/episode enrichment), details live; account login/playback pending (profile-gated) |
| Netflix | `X1XPortal.Providers.Netflix` | Tudum feed with real watch ids + synopses + details; MSL port done (RSA handshake 400 = server requires Widevine) |
| ProtonVPN | `X1XPortal.Socks5Providers.ProtonVpn` | QR fork start verified live; crypto/config offline-verified; refresh/logicals/certificate needs an account |

Build: `dotnet build X1XPortalClient.csproj -c Release` → 0 errors, 0 warnings.
Live harnesses: `tools/DisneyTest`, `tools/PrimeTest` (incl. `--fixtures`),
`tools/NetflixTest`, `tools/ProtonTest` (incl. `--qr`).

## Prime Video (`id: primevideo`)

Live-verified:
- **QR login**: `POST api.amazon.com/auth/create/codepair` → `public_code`;
  QR `https://app.primevideo.com/mytv?r=web&code=<public_code>`; poll
  `POST /auth/register` (401 = Pending, 200 → bearer tokens saved as
  `ProviderCredentials.Token`).
- **Search**: scrape `primevideo.com/search/ref=atv_nb_sr?phrase=…` → ≤40
  cards (title, entity type, detail id, poster).
- **Details**: scrape `/detail/<id>` embedded JSON → title, synopsis, Author
  (directors else cast), LengthSeconds (runtime/duration). Live: Dune
  8054 s, Dune Part Two 8922 s.
- **Recommended**: broad + genre public searches, deduped. Live: 156 hits.
- **Playback resources** (`PrimePlaybackClient`): profile → actor token →
  `detailsPageATF` envelope → `GetVodPlaybackResources` urlSets; fixture-
  verified (21/21). `GetContentAsync` populates an "Auto (DASH)" quality when
  signed in; `PrimeDashCdm` (adapted from FlowDashCdm) decrypts DASH via the
  Widevine CDM loopback. End-to-end needs a Prime account.

Pending: live account verification of playback; EPG/LiveTV (no public
channel listing; live playback needs the authenticated live flow).

## Disney+ (`id: disneyplus`)

Live-verified:
- **Homepage + collection-page feed**: `__NEXT_DATA__.stitchDocument` cards,
  following up to 4 `/browse/page-*` pages → 60 hits with posters.
- **Anonymous DSS token**: registerDevice GraphQL (app apiKey) → cached
  `extensions.sdk.token.accessToken`, region from session.
- **Search**: content `getSiteSearch` (retry on 504) → title, program type,
  runtime, year, rating, format, `Series · S# E#` / year-range enrichment,
  posters for movies and series; fallback to homepage title filter.
- **Details**: `/browse/entity-<uuid>` scrape (`DetailEntityHero`: title,
  synopsis, runtime); search-hit IDs use a cached metadata fallback
  (search contentId ≠ browse entity id).

Pending: account sign-in (MyDisney email/password; this APK has **no TV QR
sign-in**; `connectionPairing` is signed-in device linking only), playback
(`mediaPayload`/`ctr-regular` → 403 "Profile not present" anonymously;
Dmc* detail endpoints 404 anonymously), EPG/LiveTV (N/A anonymously).

## Netflix (`id: netflix`)

Live-verified:
- **Tudum feed**: `tudum/top10` + `/tv` → 19 hits with real watch ids,
  title art thumbnails, year/rating in ExtraText; embedded `top10Video`
  gives synopses.
- **Details**: `GetContentAsync` returns cached title/synopsis/runtime and
  self-heals by refreshing the feed on a cache miss.
- **Search**: title filter over the feed.

Pending: real catalogue/search (login-gated), MSL handshake (RSA fallback
returns HTTP 400 live — the Python reference fails identically; the server
requires the Widevine path), CLCS/tv_otp pairing-code QR login (needs a
`.wvd`; runtime extraction from the Chrome CDM was blocked — Round 44).

## ProtonVPN (`id: socks5-protonvpn`, SOCKS5 list source)

Live-verified:
- **TV QR start**: `GET api.protonvpn.ch/auth/v4/sessions/forks` → Selector +
  UserCode; QR `https://account.proton.me/vpn/tv/code/<UserCode>?clientId=android_tv-vpn&source=apk`;
  poll `GET auth/v4/sessions/forks/{selector}` (HTTP 422 = Pending).
- **Crypto/config (offline, 24/24 checks)**: Ed25519 generation (standard
  48-byte PKCS#8) → X25519 derivation (Python vector), wg-quick config
  golden text, QR payload format.

Code complete, untested end-to-end (needs a Proton account): refresh token →
access token, `/vpn/v2/logicals` → `Socks5Server{WireGuardConfig}` entries
(Host=logical name, Port 51820, Country, Source "protonvpn").

## Shared infrastructure

- `ProxySupport` (SOCKS5 egress) + `PortalHttp` (shared HttpClient factory
  for all four providers), provider interfaces, QR dialog, Widevine CDM host
  (`IWidevineCdm` / forged host), and the DASH-CDM loopback pattern
  (Flow → Prime).

## Not started / blocked

- EPG / LiveTV for any of the three SVOD portals (no public linear guide;
  all authenticated-only).
- Disney+ playback (`mediaPayload` request shape is obfuscated in the APK);
  Netflix playback (MSL + Widevine identity).
- Disney+ QR login (no TV QR in this APK; account is email/password).
