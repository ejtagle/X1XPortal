# VMP verified-host path — field 10 = 5 (2026-12-25)

> **Status:** this file documents the first verified-host route (trampolines in an
> injected real chrome.exe). It was later superseded by the *forged in-process*
> host — `native/x1xwvforge.dll` + the `X1XPortal.Cdms.WidevineForged` CDM
> plugin — see `VMP_FINDINGS.md` §9.9–9.10 and the README "Widevine CDM".

## Result

Licence responses now carry `License.platform_verification_status = 5`
(PLATFORM_SECURE_STORAGE_SOFTWARE_VERIFIED).

Evidence, all via `inject.exe` with `VMPN_CHSTUB=1` (chrome.exe browser process,
`vmpin.dll` injected, CDM host flow run there):

| licence server | licence | field 10 |
|---|---|---|
| proxy.widevine.com (Widevine "tears" test PSSH) | 1645 / 1646 B | **5** (3 consecutive runs) |
| MercadoPlay DRMToday (`lic.drmtoday.com`) | 985 B, 3 keys on OnSessionKeysChange | **5** |

Before (same host, no trampoline): field 10 = 1 (tampered). With VerifyCdmHost
skipped: field 10 = 0 (unverified).

## What made the difference

The CDM builds a `VmpData` attestation blob (serialized into
`ClientIdentification.vmp_data`, field 7) that lists the modules on the call
chain when a CDM entry point is invoked:

- Before: `signed_binary_info` = signed host files (chrome.exe, chrome.dll,
  widevinecdm.dll) plus name-only entries for `vmpnative.exe` (or `vmpin.dll`),
  `kernel32.dll`, `ntdll.dll`; `call_chain_file_indexes = [2,3,4,5]`;
  `current_process_file_index` absent → server says TAMPERED (1).
- Chrome's own CDM: only the three signed files; `call_chain_file_indexes =
  [2,1,0]` (widevinecdm.dll → chrome.dll → chrome.exe);
  `current_process_file_index = 0`.
- After the fix: 2213-byte VmpData, only the signed host files;
  `call_chain_file_indexes = [2,0]` (widevinecdm.dll → chrome.exe);
  `current_process_file_index = 0` → server says 5.

Implementation: a tiny `call` trampoline (`sub rsp,8; mov rax,fn; call rax;
add rsp,8; ret`) is written into 8-byte 0xCC padding in chrome.exe's own
executable image. `CreateCdmInstance` is called through it (`VerifyCdmHost_0`
too). The return address the CDM sees on the stack is then inside chrome.exe
(a VMP-signed main-exe host file) instead of our (unsigned) module.
Trampolining only `VerifyCdmHost_0` had no effect — `CreateCdmInstance` was the
call whose stack matters.

## Relevant files

- `vmpnative.cpp` / `vmpnative.exe` — standalone native CDM host
  (VerifyCdmHost_0 → InitializeCdmModule_4 → CreateCdmInstance(11) →
  Initialize → CreateSession → challenge → POST → UpdateSession loop).
- `vmpin.cpp` / `vmpin.dll` — same host as a DLL (Worker thread on DllMain).
- `inject.cpp` / `inject.exe` — launches headless chrome.exe with a temp
  profile, then CreateRemoteThread(LoadLibraryW(vmpin.dll)); job-kills the tree.
- `procscan.cpp` — scans a process's memory for a needle (used to pull the
  real Chrome CDM's VmpData out of its CdmServiceBroker utility process).
- `VMPN_CHSTUB=1` — install the chrome.exe code-cave trampolines.
- `VMPN_MEMSCAN=1` — dump windows around `widevine_cdm_version` in our own
  memory (extract the serialized ClientIdentification / vmp_data).
- `VMPN_PATCHVMP=1` — experiment: replace in-memory VmpData copies.

MercadoPlay endpoint: `vmpn_url.txt`, `vmpn_headers.txt` (x-dt-auth-token) and
`vmpn_pssh.txt` in %TEMP%, produced from
`EME_DUMP_JSON=<file> dotnet ChromeEmeProbe.dll` (MercadoPlay playback info,
PSSH for KID 633316F3-F6CB-34CD-9EBE-591B52DBC3AB). If vmpn_url.txt is absent
the host uses proxy.widevine.com with the tears PSSH.

VmpData proto layout observed: field 1 certificates, field 2 signed_binary_info
(file_name 1, certificate_index 2, binary_hash 3, flags 4, signature 5),
field 6 host_file_indexes, field 7 call_chain_file_indexes,
field 8 current_process_file_index.

## Caveats

- This document describes the injection-based proof: the CDM ran inside a real
  chrome.exe process (VMP-signed main module) via `VMPN_CHSTUB=1` trampolines.
  The app does not use this route.
- The shipped `X1XPortal.Cdms.WidevineForged` CDM plugin instead forges the VMP
  host in-process with `native/x1xwvforge.dll` (mapped chrome.exe image, PEB
  image fields, fake GetHandleVerifier, code-cave trampolines) — committed and
  integrated; see `VMP_FINDINGS.md` §9.9–9.10.
- The injection tools here (`vmpin.dll`, `inject.exe`, …) remain experimental
  investigation tools; the forged host path is the committed one.
