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

## Widevine CDM module (optional)

The app ships no CDM and no keys. DRM-protected streams are decrypted through
an external **Widevine CDM module** you supply: a managed .NET assembly named
`widevine.dll` that implements the contract in
`X1XPortal.Abstractions/IWidevineCdm.cs`:

```csharp
public interface IWidevineCdm : IDisposable
{
    byte[] Challenge(ReadOnlySpan<byte> psshBox);        // → POST to the license server
    void   Update(ReadOnlySpan<byte> licenseResponse);   // ← license accepted, keys loaded
    byte[] Decrypt(ReadOnlySpan<byte> sample, ReadOnlySpan<byte> keyId,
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

The module must expose a public class implementing `IWidevineCdm` with a public
parameterless constructor. Drop the assembly at `plugins\widevine\widevine.dll`
(or `plugins\widevine.dll`, or next to the exe). `WidevineCdmHost.TryCreate(out
var error)` loads it dynamically into its own `AssemblyLoadContext` (the
contract assembly is unified with the host's) and creates a fresh CDM per
playback session; `WidevineCdmHost.IsAvailable()` tells whether a module is
installed. If the module is missing or broken, `TryCreate` returns null with an
error message and nothing else in the app is affected.

## Project layout

```
X1XPortalClient/
├── Program.cs                  entry point
├── Crypto/PortalCrypto.cs      3DES-ECB wire crypto (verified against the original)
├── DeviceIdentity.cs           synthetic device profile (FocuzIdentityHelper port)
├── Portal/
│   ├── PortalClient.cs          HTTP stack: encryption, headers, failover, endpoints
│   ├── PortalModels.cs          request/response beans
│   ├── Session.cs               userId / userToken / portalCode session state
│   ├── CommunityIptv.cs          world_ip_tv + iptv-org fetch, dedupe, disk cache
│   ├── M3uEntry.cs               extended-M3U parser (EXTINF attrs, EXTVLCOPT headers)
│   └── CountryNames.cs           alpha-2 → CLDR country names (category source)
├── PlaybackResolver.cs          CDN matching + candidate URL builder
├── VlcLauncher.cs               VLC discovery + launch
├── AppSettings.cs               %APPDATA% persistence
├── Gfx/flags/                   country flag PNGs — embedded into the exe at build time
└── UI/
    ├── LoginForm.cs             sign-in
    ├── MainForm.cs              tabs: Live TV / Movies & Series / Search
    ├── MainForm.Details.cs      details panel + playback selection
    ├── FlagImage.cs             embedded flag bitmaps (country/language → flag)
    ├── ImageLoader.cs           poster cache
    └── SubtitleHttp.cs          subtitle downloads
```

See **X1X_Portal_API_Reference.docx** for the full server API documentation.
"# X1XPortal" 
