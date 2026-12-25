# X1X Portal Client (Windows)

A native Windows (WinForms, .NET 8) client for the **Xuper / X1X** IPTV portal
(the system the `x1x.apk` Android app talks to). It signs in with your existing
account, browses live channels, movies and series with artwork and EPG, and
plays streams in **VLC**.

Everything this app does is client-side only: it speaks the same public HTTP
API of the portal your credentials already grant you access to. It does not
modify, patch or repackage the original app in any way.

---

## Features

* **Sign in** with your existing Xuper credentials (`v8/login`) — automatic
  session keep-alive via the heartbeat (`v5/heartbeat`), token rotation included.
* **Live TV** — the full channel list (`v6/getLiveData`) with filter-as-you-type,
  channel details and **EPG** (`v3/getProgram`). Country categories carry
  real flag icons (embedded in the exe from `Gfx/flags/`), and the
  audio/subtitle pickers show the matching flag next to each track.
* **Community IPTV lists** — in addition to the portal's channels, the Live TV
  tab aggregates the public community lists
  [Romaxa55/world_ip_tv](https://github.com/Romaxa55/world_ip_tv) and
  [iptv-org/iptv](https://github.com/iptv-org/iptv). They are grouped under
  their country categories (merged with the portal's own categories), shown
  only once (de-duplicated by URL and by name), cached on disk for 12 hours,
  and play with the same Play button / player as portal channels. See
  "Community IPTV lists" below.
* **Movies & Series** — the portal's home sections and column tree
  (`getHome`, `getNextColumns`, `v3/getColumnContents`), full detail records
  (`v4/getItemData`), posters, and text search across the catalogue
  (`v3/searchByName`).
* **Details + playback selection** for every channel / movie / series:
  * quality variants (live `liveAddressList`, VOD `totalMovieList`),
  * audio tracks (VOD `movieList` — each audio rendition has its own
    contentId + license),
  * subtitle tracks (`subtitleList` — files are downloaded and handed to VLC
    automatically),
  * episode picker for series (`startPlayVOD` episode list).
* **Play in VLC** — one button resolves the stream URL and launches VLC
  (`--sub-file` is set when you pick a subtitle).
* Standard Windows networking — **VPN / system proxy applies automatically**,
  no special configuration needed.

## Requirements

* Windows 10/11 (x64)
* [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
* [VLC media player](https://www.videolan.org/vlc/) (the app finds it in the
  registry / Program Files, or asks once)

## Build

```
dotnet build -c Release
```
or publish a self-contained folder:
```
dotnet publish -c Release -r win-x64 --self-contained false -o publish
```
`build-windows.bat` runs the publish step for you. The project also builds
cross-platform (`EnableWindowsTargeting`) so you can compile it on any machine
with the .NET 8 SDK.

## Where things are stored

Settings live in `%APPDATA%\X1XPortalClient\settings.json`:
server addresses, remembered credentials (plaintext — same as the original
app's `user_password_new` preference; uncheck *Remember* to store nothing),
VLC path, the persisted synthetic-device seed, and the two stream URL
templates.

## How playback resolution works — please read

The original app assembles the **final stream URL inside a native P2P-CDN SDK**
(`libranger-jni.so`, the "Ranger" engine): it receives the CDN list from
`v14/getSlbInfo` plus the `playCode`/`license` pair and constructs the URL
internally — the Java layer never sees the template, so no independent client
can copy it verbatim from static analysis alone.

This client therefore:

1. fetches the CDN list once (`v14/getSlbInfo`),
2. matches your selected quality/audio (`playCode` + `license` + `tag`) against
   the CDN entries (same tag-matching the original does),
3. builds **candidate URLs** from a configurable template
   (`Tools → Stream URL templates…`; default
   `{main_addr}/{playCode}.{ext}?license={license}&token={token}&{gslb_params}`),
   plus every raw `url_list` entry and its `link=` parameter,
4. shows all candidates in the **Stream** combo — press **Play** to try the
   selected one in VLC, **Copy URL** to take it elsewhere, and
   **Playback data…** to see every raw field (playCode, license, CDN
   addresses, tokens, gslb params) so you can identify the working pattern.

If the default template does not play for your provider, open
**Playback data…**, compare the raw fields with a stream the Android app
plays, and pin the correct template once — it is saved in settings. The
companion document **X1X_Portal_API_Reference.docx** documents the whole
protocol, including everything known about the playback chain and its
limits.

## VPN / geo-restrictions

The app uses the normal Windows network stack. If your country blocks the
portal or the CDN, start the VPN (system-wide) before launching the app —
traffic then flows through it automatically, including to the streaming
servers. There is nothing special to configure in the app itself. The
original app's trust-all TLS behaviour is mirrored by default (editable in
`settings.json` → `AcceptAllCertificates`) because some of the portal's
certificates do not validate against standard roots.

## Community IPTV lists

The Live TV tab merges two public community catalogues into the portal's own
channel list, under their respective country categories:

| Source | What is used |
| --- | --- |
| `Romaxa55/world_ip_tv` (`output/`) | one `{cc}.m3u` per country, `{cc}-{region}.m3u` subnational files, `int.m3u` |
| `iptv-org/iptv` (`streams/`) | one `{cc}.m3u` per country, `{cc}_{provider}.m3u` provider subsets |

Behaviour:

* **Categories** — each file's country code is turned into its CLDR English
  short name ("United States", "Russia", …) and used as the category, so
  entries from both repos land in the same tree node as each other (and next
  to the portal's own categories, e.g. "Mexico" / "México" stay distinct but
  consistent). The file list of each repo is discovered from jsDelivr's
  package listing, so new countries appear automatically.
* **De-duplication** — a stream is listed once even if it appears in several
  files or in both repos (exact URL match); the same station name within the
  same country with different mirror URLs also collapses to one entry
  (world_ip_tv's listing wins — its names carry quality information).
* **Caching** — the merged catalogue is cached in
  `%APPDATA%\X1XPortalClient\cache\` for 12 hours. If GitHub is unreachable
  and no fresh copy exists, the last catalogue is served for up to 30 days.
  *Data → Refresh everything (F5)* clears the cache and re-downloads.
* **Playback** — community channels carry a direct stream URL and play with
  the same Play button / mpv / VLC path as portal channels. Entries that
  require specific HTTP headers (`#EXTVLCOPT:http-user-agent=…`,
  `#EXTVLCOPT:http-referrer=…`) are routed through the app's local media
  proxy, which attaches them and also handles HLS playlist rewriting.
  A few entries are geo-blocked or intermittently offline — that is inherent
  to these community lists; the stream combo shows the raw URL so it can be
  copied elsewhere.

## Widevine CDM (DRM playback)

DRM-protected streams (Widevine-encrypted DASH, e.g. MercadoPlay and Flow) are
decrypted through a **Widevine CDM** supplied by a **CDM plugin** — one DLL per
CDM implementation in `plugins\cdm\` (see [Plugin kinds](#plugin-kinds)).
Two CDM plugins ship with the app:

1. **`X1XPortal.Cdms.WidevineForged`** — drives the browser's native
   `widevinecdm.dll` inside a forged VMP host (native `x1xwvforge.dll`), so the
   licence reports platform verification field 10 = 5. This one is picked
   when it constructs (its DLL name sorts first).
2. **`X1XPortal.Cdms.WidevineNative`** — the plain managed host over the
   browser's native `widevinecdm.dll`.

`WidevineCdmHost.TryCreate` scans `plugins\cdm\*.dll` in file-name order, loads
each into its own `AssemblyLoadContext` (contracts unified with the host's) and
instantiates every public class implementing `IWidevineCdm` with a public
parameterless constructor. The first plugin that constructs wins; a missing or
broken plugin is skipped, never fatal. Each playback session gets a fresh CDM
instance. *Tools ▸ Widevine CDM…* shows the CDM plugin DLLs and the browser CDM
path; the status bar shows the active CDM's `DisplayName`.

### Browser native CDM (auto-discovered)

The browser's `widevinecdm.dll` is auto-discovered at runtime; no extra install
is needed if a Chromium browser is present. `WidevineCdmHost` searches, newest
version first:

* `C:\Program Files\Google\Chrome\Application\<version>\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll`
* `C:\Program Files (x86)\Google\Chrome\Application\…` and the Edge equivalents
* `%LOCALAPPDATA%\Google\Chrome\User Data\WidevineCdm\…` (CDM downloaded by Chrome)

The CDM is loaded with `LoadLibraryW` and driven exactly like Chromium does
(mirrors `inputstream.adaptive`'s `WVCdmAdapter`):

* **Module init** — `InitializeCdmModule_4()` once per process, after loading
  `dxva2.dll` (Chromium's `cdm_module.cc` sequence).
* **Instance** — `CreateCdmInstance(version, "com.widevine.alpha", …)` tries
  interface versions 12 → 11 → 10 and picks the highest the CDM accepts.
* **VMP host verification** — in the plain `WidevineNative` plugin it is skipped
  by default (like Kodi's inputstream.adaptive). Calling `VerifyCdmHost_0` from
  a custom .NET host makes the CDM report `PLATFORM_TAMPERED` (the running exe
  is not a VMP-signed Chrome binary) and DRMToday answers the license request
  with HTTP 403 / `x-dt-resp-code 10001`. Set `X1X_ENABLE_VMP=1` to try it
  anyway. The `WidevineForged` plugin instead runs the CDM in a forged VMP
  environment (mapped chrome.exe image, fake GetHandleVerifier) so host
  verification succeeds — see `tools/VmpNative/VMP_FINDINGS.md`.
* **Session flow** — `Initialize(false,false,false)` → wait `OnInitialized` →
  `CreateSessionAndGenerateRequest` (PSSH) → `OnSessionMessage` (challenge) →
  POST to the license server → `UpdateSession` (license, possibly several
  certificate round-trips) → `Decrypt` per sample. Each playback session gets a
  fresh CDM instance, and all CDM calls run on one dedicated thread.
* **CENC decryption** — `senc`-driven subsample map (`clear` 16-bit + protected
  32-bit) and 8/16-byte per-sample IV; for CENC the CDM is fed the concatenated
  encrypted bytes as one subsample block (the Kodi `WVCencSingleSampleDecrypter`
  approach) and the clear bytes are spliced back afterwards.
* **SSAI + per-track keys** — MercadoPlay interleaves clear ad periods with
  protected content; the parser picks a protected period. DRMToday-style
  licenses can carry keys whose IDs only match some video AdaptationSets (e.g.
  the 480p/360p/… AS matches the "SD" key while the 1080p AS KID is absent), so
  after `Update` the track whose KID is actually usable is chosen automatically.
  The synthesized manifest routes only those tracks through the loopback server
  (`/t/<n>/init`, `/t/<n>/<segmentNumber>`) and drops clear-ad periods,
  unrouted AdaptationSets/Representations and `<BaseURL>` elements.

### Writing a CDM plugin

A CDM plugin is a .NET assembly exporting a public class implementing the
contract in `X1XPortal.Abstractions/IWidevineCdm.cs`:

```csharp
public interface IWidevineCdm : IDisposable
{
    byte[]  Challenge(ReadOnlySpan<byte> psshBox);        // → POST to the license server
    byte[]? Update(ReadOnlySpan<byte> licenseResponse);   // follow-up challenge, or null when done
    byte[]  Decrypt(ReadOnlySpan<byte> sample, ReadOnlySpan<byte> keyId,
                    ReadOnlySpan<byte> iv, ReadOnlySpan<CencSubsample> subsamples);
}
```

* **`Challenge`** builds the license request for a PSSH box (the `pssh` box in
  the DASH manifest's `ContentProtection`); the caller POSTs the returned
  bytes to the license server.
* **`Update`** installs the license server response (loads the content keys).
* **`Decrypt`** decrypts one CENC sample: `keyId` is the track's 16-byte KID,
  `iv` the per-sample IV (8 or 16 bytes per `tenc`) and `subsamples` the
  clear/encrypted byte map (empty = the whole sample is encrypted). It returns
  the clear bytes.
* Errors are reported by throwing `WidevineCdmException`.

The class must be public, implement `IWidevineCdm` and have a public
parameterless constructor. Drop the DLL into `plugins\cdm\` (any file name;
plugins are tried in file-name order, so a name sorting before the shipped ones
takes precedence). Optional capabilities:

* **`IWidevineKeyInventory`** — `UsableKeyIds`: KIDs the CDM reported usable
  after `Update`; MercadoPlay uses it to pick the video track the licence
  actually covers.
* **`IWidevineCdmInfo`** — `DisplayName`: shown in the status bar / CDM info
  dialog.

`WidevineCdmHost.TryCreate(out var error)` loads the plugin into its own
`AssemblyLoadContext` and creates a fresh CDM per playback session;
`WidevineCdmHost.IsAvailable()` tells whether any CDM plugin DLL is present in
`plugins\cdm\`. If no plugin is available or all fail, `TryCreate` returns null
with an error message and nothing else in the app is affected.

### Test harness

`tools\CdmTest` exercises the whole path against the installed browser CDM and
the CDM plugin in `plugins\cdm\`: plugin load, module init, instance creation,
a synthesized Widevine PSSH → challenge bytes, and a synthetic decrypt. Run:

```
dotnet run --project tools\CdmTest
```

`tools\ForgedCdmTest` drives the forged CDM plugin through the licence server
and checks `platform_verification_status` (field 10) = 5.

## Plugin kinds

Plugins are DLLs under `plugins\` beside the executable, in three folders, each
with its own host:

| kind | folder | contract | loader |
|---|---|---|---|
| **VOD / LiveTV providers** | `plugins\vod\` | `IContentProvider` / `ILiveChannelListProvider` / `IEpgProvider` (+ `IPortalBackend` for the portal) | `ProviderHost` / `PortalHost` |
| **SOCKS5 list providers** | `plugins\socks5\` | `ISocks5ListProvider` — one DLL per list source | `Socks5Host` |
| **CDM plugins** | `plugins\cdm\` | `IWidevineCdm` — one DLL per CDM implementation | `WidevineCdmHost` |

* `plugins\vod\`: `X1XPortal.Providers.*` (CanelaTV, CineAr, CommunityIptv, Flow,
  MercadoPlay, Plex, PlutoTV, Portal, YouTube).
* `plugins\socks5\`: one plugin per source —
  `X1XPortal.Socks5Providers.Geonode`, `.ProxyScrape`, `.TheSpeedX`, `.VpnLat`
  (the last is a WireGuard egress profile source, surfaced through the same
  `Socks5Server.WireGuardConfig` field).
* `plugins\cdm\`: `X1XPortal.Cdms.WidevineForged` (forged VMP host, native
  `x1xwvforge.dll`, licence field 10 = 5) and `X1XPortal.Cdms.WidevineNative`
  (plain Chrome widevinecdm.dll host).  The first plugin that constructs wins;
  if the DLL is missing/broken the host tries the next one.

A plugin is an assembly exporting a public class implementing the kind's
contract with a public parameterless constructor; it is loaded into its own
`AssemblyLoadContext` (contracts unified with the host).

### Proxy transport

Per-country SOCKS5 proxies (`AppSettings.Proxies`) carry provider HTTP traffic
and playback egress.

* **HttpClient / provider traffic** uses .NET's built-in SOCKS5 support — a
  `socks5://` `WebProxy` on `SocketsHttpHandler`/`HttpClientHandler` (optional
  user/password, hostname sent to the proxy for resolution). No bridge.
* **mpv**: the first time a given mpv binary is seen, `MpvCapabilities` runs
  `mpv.exe --list-options` once and checks for `--curl-enabled` — that option
  only exists when mpv has the libcurl network backend, whose `--http-proxy`
  accepts `socks5h://[user:pass@]host:port`. With it, mpv gets the SOCKS5 URL
  directly (no bridge). The result is cached in settings
  (`mpvSupportsSocks5`, `mpvProbeId` = path|size|mtime of the binary) and
  re-probed when the executable changes.
* **mpv without libcurl** (FFmpeg-only: it silently ignores non-http:// proxy
  URLs) and **VLC** (`--http-proxy` is HTTP-only) still get the loopback
  HTTP→SOCKS5 bridge URL.
* The Network / proxies dialog shows the autodetection result and has an
  override checkbox (“Always use the HTTP→SOCKS5 bridge for mpv”) →
  `forcePlayerProxyBridge` in settings.json.
* WireGuard playback sessions (VPN.lat profiles) expose their loopback SOCKS5
  server the same way: native SOCKS5 for libcurl mpv, bridge for the rest.

### QR-code / device-link sign-in

Components can optionally implement `IQrLoginProvider`
(`X1XPortal.Abstractions/IQrLoginProvider.cs`): `StartQrLoginAsync` returns a
`QrLoginStart` (LoginId, Payload to encode as QR, ExpiresAt, optional
DisplayCode / Instructions) and `PollQrLoginAsync(loginId)` returns Pending /
Confirmed (with credentials) / Expired / Failed. The provider-credentials dialog
renders a **Sign in with QR code…** button for such components and opens
`QrLoginForm` (QR image + optional short code + status, polled every 2 s). On
success the returned credentials are stored in `ProviderCredentials` and applied
through the ordinary `ConfigureAsync` path.

Implemented by:

* **Portal (Xuper)** — `qr/token` (`{type:"2"}` → `{qrtoken}`, shown as the QR
  payload); the phone app approves it and the host polls `v5/qr/getResult`
  (`{qrtoken}` → `status` / `userInfo`). Confirmed `userInfo` (userId +
  userToken + portalCode JSON) is saved as `ProviderCredentials.Token`;
  `PortalClient.ConfigureAsync` installs it directly into the session.
* **Plex** — PIN / link-code flow: `POST https://plex.tv/api/v2/pins` gives a
  4-character code + pin id (the QR opens `https://plex.tv/link`, the code is
  shown under it), `GET https://plex.tv/api/v2/pins/{id}` returns `authToken`
  once approved. The token is stored as `ProviderCredentials.Token` (same as a
  pasted X-Plex-Token).

* **Canela TV** — OAuth device grant (from the Android TV app):
  `POST https://auth.canela.tv/oauth/device/code` with the TV app's
  `client_id` / scope / Auth0 audience → `device_code`, `user_code`,
  `verification_uri_complete`; the QR encodes the verification URI, the code
  is shown underneath; `POST https://auth.canela.tv/oauth/token`
  (`grant_type=urn:ietf:params:oauth:grant-type:device_code`) is polled until
  it returns `access_token` / `refresh_token` (stored as the Token JSON).
* **Mercado Play** — `POST https://login-tv.mercadolibre.com/login/transactions`
  (navigation + context) → a `qr_identification` challenge transaction;
  `POST https://api.mercadolibre.com/mplay/login/qr_challenge` (headers
  `site_id`/`version`) → `challenge_id`, `challenge_code`, `qr_code`,
  `interval`, `ttl`; `POST …/qr_challenge/{id}/status` → `pending` /
  `approved` / `expired`; on `approved`, `PATCH` the transaction's challenge
  href with `{responses:[{answer:{transaction_code},code:"qr_identification"}]}`
  → `access_token` / `refresh_token`.
* **Flow** — "EasyLogin" (Android TV): `GET
  https://easylogin.app.flow.com.ar/easylogin/v1/code` → code + sessionID;
  WebSocket `wss://easylogin.app.flow.com.ar/` receives `{"method":"code"}`,
  we send `{"method":"start","data":{sessionId,code,SDK:true,…}}`; the QR is
  `https://web.app.flow.com.ar/easyLogin?code=<code>`; the server pushes
  `method:"flowaccesstoken"` with `{flowaccesstoken,accountId,crm,flowName}`.
* **Pluto TV** — activation code (Viacom auth suite): `POST
  https://auth.mtvnservices-q.mtvi.com/accessToken?clientId=paramount-plus-androidtv&countryCode=us`
  → applicationAccessToken (Bearer); `POST …/access/activationCode` with
  `{secondScreenEntryPoint:"viacomAccountSignIn", mvpdCode:null}` →
  `activationCode` + `activationUrl` (QR = `activationUrl + "?activationCode=" + code`);
  `GET …/access/activationCode/{code}` → `signInStatus`
  (`notStarted`/`started`/`succeeded`/`failed`/`cancelled`); on success a fresh
  accessToken is fetched.

QR rendering uses the `QRCoder` NuGet package.

## Streaming portal providers (Disney+ / Prime Video / Netflix)

These three Android-TV streaming apps are being reverse-engineered; the full
research log is in `tools/StreamingPortals/FINDINGS.md`.

* **Prime Video** (`X1XPortal.Providers.PrimeVideo`, id `primevideo`)
  * QR login: `POST https://api.amazon.com/auth/create/codepair` → `public_code`;
    QR is `https://app.primevideo.com/mytv?r=web&code=<public_code>`; poll
    `POST https://api.amazon.com/auth/register` (401 `Unauthorized` = pending,
    200 returns the bearer tokens on approval). Live-verified.
  * Search: public primevideo.com search-page scraping (40 cards).
  * Details: public `/detail/<id>` page scrape (title, synopsis).
  * Recommended: broad public search queries (popular / amazon original).
  * Playback: not wired yet.
* **Disney+** (`X1XPortal.Providers.DisneyPlus`, id `disneyplus`)
  * homepage Next.js `__NEXT_DATA__` feed with titles + posters — live.
  * anonymous DSS device token: GraphQL `registerDevice` with the app apiKey
    (`Authorization: Bearer <apiKey>`), token at
    `extensions.sdk.token.accessToken` (14 400 s).
  * real search via the content `getSiteSearch` endpoint — live
    (“moana” → 15 hits).
  * details from the homepage `DetailEntityHero` node; search hits get a cached
    title/runtime fallback.
  * Sign-in: MyDisney e-mail/password only (this APK has no TV QR sign-in);
    playback needs a signed-in profile (anonymous → 403 “Profile not present”).
* **Netflix** (`X1XPortal.Providers.Netflix`, id `netflix`) — scaffold only.
  The TV pairing-code login (8 digits at netflix.com/tv2) is MSL/CLCS based and
  needs a port of the MSL handshake (public reference: Lealdream/MSL).
* **ProtonVPN** SOCKS5 source (`X1XPortal.Socks5Providers.ProtonVpn`) — TV QR
  login via the session fork (`auth/v4/sessions/forks`; QR
  `account.proton.me/vpn/tv/code/<code>`) — live; server list / WireGuard
  config still pending.

EPG / LiveTV: these SVOD portals do not expose a linear guide; none implemented.

## Project layout

```
X1XPortalClient/
├── Program.cs                  entry point
├── AppSettings.cs               %APPDATA% persistence
├── PlayerLauncher.cs            mpv / VLC launch (per-player options, proxy transport choice)
├── MpvLauncher.cs / VlcLauncher.cs
├── MpvCapabilities.cs           one-time mpv probe (libcurl backend → native SOCKS5), cached in settings
├── Playback/                    per-playback SOCKS5 proxy + WireGuard tunnel
│   ├── Socks5ProxyServer.cs
│   ├── PlaybackProxySession.cs
│   ├── PlaybackProxies.cs
│   └── WireGuardTunnel.cs
├── Relay/                       local HLS/media proxy (header injection, manifest rewrite)
│   ├── MediaProxy.cs
│   └── HlsManifest.cs
├── UI/
│   ├── BootstrapForm.cs         anonymous-first boot → MainForm
│   ├── MainForm.cs              tabs: Live TV / Movies & Series / Search / Guide
│   ├── MainForm.Details.cs      details panel + playback selection
│   ├── MainForm.Providers.cs    provider wiring (search, play, credentials)
│   ├── MainForm.Guide.cs        EPG tab
│   ├── EpgService.cs / EpgGrid.cs
│   ├── ProviderLoginDialog.cs / ProxySettingsDialog.cs
│   ├── QrLoginForm.cs            QR / link-code sign-in dialog (IQrLoginProvider)
│   ├── FlagImage.cs / LanguageFlag.cs / CountryFlag.cs / SourceIcons.cs
│   ├── ImageLoader.cs / ListCache.cs / SubtitleHttp.cs
│   └── PlayerLauncher.cs        (see root)
├── X1XPortal.Abstractions/      contracts shared by app + plugins
│   ├── IWidevineCdm.cs           CDM contract (+ IWidevineCdmCapabilities: key inventory / display name)
│   ├── IQrLoginProvider.cs       optional QR / device-link sign-in capability
│   ├── WidevineCdmHost.cs        CDM plugin loader (plugins\cdm\*.dll) + browser CDM discovery helpers
│   ├── PluginPaths.cs            the three plugin kinds and their folders
│   ├── IContentProvider.cs / ProviderHost.cs   VOD/LiveTV provider plugin host (plugins\vod\)
│   ├── ISocks5ListProvider.cs / Socks5Host.cs  SOCKS5 provider plugin host (plugins\socks5\)
│   ├── IPortalBackend.cs / PortalHost.cs       portal backend plugin (plugins\vod\)
│   └── …                        models, session, crypto, cache, ProxySupport (SOCKS5 / bridge)
├── X1XPortal.Providers.*/       VOD/LiveTV provider plugins (Portal, MercadoPlay, Flow, …) → plugins\vod\
├── X1XPortal.Socks5Providers.*/ SOCKS5 source plugins (Geonode, ProxyScrape, TheSpeedX, VpnLat) → plugins\socks5\
├── X1XPortal.Cdms.WidevineForged/  CDM plugin: forged VMP host (native x1xwvforge.dll) → plugins\cdm\
├── X1XPortal.Cdms.WidevineNative/  CDM plugin: Chrome native widevinecdm.dll host → plugins\cdm\
├── ThirdParty/TqkLibrary.VpnClient/  vendored WireGuard client
├── tools/CdmTest/               console harness: CDM load/init/challenge/decrypt
├── tools/ForgedCdmTest/         forged-CDM licence field-10 test
├── Gfx/flags/                   country flag PNGs — embedded into the exe at build time
└── native/nsig.dll              QuickJS n-sig solver (YouTube provider)
```

See **X1X_Portal_API_Reference.docx** for the full server API documentation.
"# X1XPortal" 
