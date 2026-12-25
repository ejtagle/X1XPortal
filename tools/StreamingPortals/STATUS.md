# Streaming portals — status snapshot

(Working notes are in FINDINGS.md; this is the short "what works" table.)

| plugin | assembly | state |
|---|---|---|
| Prime Video | `X1XPortal.Providers.PrimeVideo` | QR login live; search/details/recommended live; playback pending |
| Disney+ | `X1XPortal.Providers.DisneyPlus` | feed, real search, details live; account login/playback pending |
| Netflix | `X1XPortal.Providers.Netflix` | scaffold; MSL port in progress (handshake blocked 400) |
| ProtonVPN | `X1XPortal.Socks5Providers.ProtonVpn` | QR login live; server list/WireGuard pending |

Build: `dotnet build X1XPortalClient.csproj -c Release` → 0 errors; DLLs land in
`bin/Release/net8.0-windows/plugins/` (VodPlugin for providers, Socks5Plugin for
ProtonVPN).

## Prime Video (`id: primevideo`)

Live-verified:
- **QR login** (`IQrLoginProvider`): `POST api.amazon.com/auth/create/codepair`
  → `public_code`; QR `https://app.primevideo.com/mytv?r=web&code=<public_code>`;
  poll `POST /auth/register` (401 `Unauthorized` = Pending, 200 → bearer tokens
  saved as `ProviderCredentials.Token`).
- **Search**: scrape `primevideo.com/search/ref=atv_nb_sr?phrase=…` → ≤40 cards
  (title, entity type, detail id, poster). Live: "reacher" → 40.
- **Details**: scrape `/detail/<id>` → title, description; year/runtime present.
  Live: Reacher - Season 4.
- **Recommended**: broad public searches ("popular" + "amazon original"),
  deduped. Live: 79 hits.
- Regions list, proxy configurable, Token auth.

Pending: playback (needs device bearer from QR + DRM licence endpoints:
GetVodPlaybackResources / GetWidevineLicense / GetPlayReadyLicense), richer
details from the JSON API, EPG/LiveTV (not exposed by the SVOD app).

## Disney+ (`id: disneyplus`)

Live-verified:
- **Homepage feed** (`GetRecommendedAsync`): disneyplus.com Next.js
  `__NEXT_DATA__.stitchDocument` cards → 29 hits with posters (ripcut CDN).
- **Anonymous DSS token**: registerDevice GraphQL with app apiKey (see findings;
  `extensions.sdk.token.accessToken`, region from session) → cached.
- **Search** (`SearchAsync`): content `getSiteSearch` (version 5.1, region from
  session) → 15 hits for "moana" (title, program type, runtime, poster);
  fallback to homepage title filter.
- **Details** (`GetContentAsync`): `/browse/entity-<uuid>` page scrape
  (`DetailEntityHero`: title, synopsis, runtime); search-hit IDs use a cached
  title/runtime fallback (search contentId ≠ browse entity id).

Pending: account sign-in (MyDisney email/password; this APK has **no TV QR
sign-in**), profiles, playback (anonymous → 403 "Profile not present"), full
details for search hits, explore search 400, EPG/LiveTV (N/A).

## Netflix (`id: netflix`)

- `NetflixProvider` scaffold only (all content methods empty).
- MSL C# port so far: `MslCrypto` (AES-CBC chunk, HMAC, GZIP), `MslMessage`
  (header/message create, concat parse, payload decrypt), `MslSession`
  (send/parse), `MslTvHandshake.RsaHandshakeAsync`, `MslTvBootstrap`
  (Android TV config → nfvdid, AUI startup URL, pathEvaluator).
- Live: config 200 + nfvdid, AUI 200, healthcheck 200, pathEvaluator 200 —
  but the **RSA MSL handshake returns HTTP 400** (empty body). tv_otp reference
  always uses the Widevine handshake path and an ESN derived from a real
  Widevine system id; no `.wvd` is available on this machine.
- Pending: real MSL handshake (need `.wvd` or valid Widevine path), CLCS/tv_otp
  pairing-code flow, catalogue/search.

## ProtonVPN (`id: socks5-protonvpn`, SOCKS5 list source)

Live-verified:
- **TV QR login**: `GET api.protonvpn.ch/auth/v4/sessions/forks` (headers
  `x-pm-appversion: android_tv-vpn@5.22.38.0+apk`, `x-pm-apiversion: 4`) →
  Selector + UserCode; QR `https://account.proton.me/vpn/tv/code/<UserCode>?clientId=android_tv-vpn&source=apk`;
  poll `GET auth/v4/sessions/forks/{selector}` (HTTP 422 = Pending) → fork
  response JSON saved as the provider token.
- Surfaced in the credentials dialog (SOCKS5 providers with IAuthConfigurable
  are included).

Pending: refresh token → access token, `/vpn/v2/logicals` (needs auth),
certificate/WireGuard config generation → actual `Socks5Server` entries.

## Not started

- EPG / LiveTV for any of the three SVOD portals (they expose no linear guide).
- Shared code refactors beyond reusing `ProxySupport`, the QR dialog and the
  provider interfaces.

## Addendum (rounds 34-38)

- Disney+ search hits: poster thumbnail from `image.tile` + `programType · year · rating`
  in ExtraText (e.g. `movie · 2016 · PG`); search-hit full details still only
  title/runtime (search contentId is a different id space from web entity UUIDs).
- Prime Video details: Title from `parentTitle`, Author from directors.
- ProtonVPN (code, not yet verified against a signed-in account):
  - `auth/v4/refresh` (UID + RefreshToken → AccessToken, RefreshToken, ExpiresIn);
  - `/vpn/v2/logicals` fetch (Bearer + x-pm-uid) → logicals (ExitCountry, Name,
    first server EntryIP + X25519PublicKey) → SupportedCountries;
  - Ed25519 key (BouncyCastle) → `POST /vpn/v1/certificate`
    (ClientPublicKeyMode "EC", DeviceName "Android TV", Mode "session");
    X25519 private derivation verified against Python;
  - `GetServersAsync` builds `Socks5Server{WireGuardConfig}` per logical
    (Host=logical name, Port 51820, Country, Source "protonvpn",
    ProtonWireGuard.BuildConfig with EntryIP:51820 / X25519PublicKey).
- Netflix: MSL C# port (crypto/message/session/RSA handshake/bootstrap incl.
  pathEvaluator) — RSA handshake returns HTTP 400; no .wvd on this machine.
