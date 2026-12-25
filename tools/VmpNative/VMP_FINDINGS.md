# Widevine VMP / field 10 — full findings (2026-12-25)

Status (final): **field 10 = 5 (PLATFORM_SECURE_STORAGE_SOFTWARE_VERIFIED)**.
Two ways now work:
1. inject a native host into a real headless chrome.exe and route
   CreateCdmInstance through a trampoline in chrome.exe's code padding (§6), and
2. **forged, no injection**: in our own `vmpnative.exe` process — LoadLibraryEx
   the chrome.exe image, trampoline through its cave (CAVEIDX=5), PEB
   ImageBaseAddress/ImagePathName → chrome.exe, fake GetHandleVerifier →
   VmpData 2213, chain [2,0], current_process_file_index 0 → field 10 = 5 (§9.9).

This is now integrated in the .NET app: `native/x1xwvforge.dll` (C++ host with
the forge) + the managed `ForgedWidevineCdm` CDM plugin
(`X1XPortal.Cdms.WidevineForged`, in `plugins\cdm\`), chosen by
`WidevineCdmHost.TryCreate`.  Tested end-to-end: `tools/ForgedCdmTest` and
`tools/CdmTest real` (MercadoPlay: licence 985 B field 10 = 5, decrypt OK). See
§9.10.

The investigation of HOW the CDM computes the VmpData call chain is in §9
(CSBT is Chromium's handle-verifier stack tracking, not the chain; imported
unwind APIs are never called; the exact internal walker is not fully reverse
engineered — but its behaviour is characterised by the trampoline experiments).

---

## 1. Environment / commands

- Windows, .NET 8; repo `G:\workspace\X1XPortal` (cwd `G:\workspace`).
- Chrome **159.0.8154.113**:
  - `C:\Program Files\Google\Chrome\Application\chrome.exe`
  - `...\159.0.8154.113\chrome.dll`, `chrome.dll.sig`, `chrome.exe.sig`
  - `...\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll`
    (+ `.sig`), CDM version **4.10.3112.0**.
- Python: `C:\Users\ejtagle\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe`
  (capstone installed).
- MSVC: `call "C:\Program Files\Microsoft Visual Studio\18\Enterprise\VC\Auxiliary\Build\vcvars64.bat"`
  then e.g. `cl /nologo /O2 /EHsc /std:c++17 vmpnative.cpp /Fe:vmpnative.exe /link winhttp.lib crypt32.lib`.
- `dumpbin /imports` of the CDM is at `%TEMP%\cdm_imports.txt`.
- Licence field-10 parser: `%TEMP%\pvstat.py <licence.bin...>`.
- Generic protobuf dumper: `%TEMP%\pb_dump.py`; RVA disassembler helpers
  `%TEMP%\disx.py`, `tools\VmpTrace\disasm_range.py`.
- Recent artefacts: `%TEMP%\vmpn_*.txt` logs, `%TEMP%\vmpnative_roundN.bin`
  (last licence response), `%TEMP%\vmpnative_memscanN.bin` (memory dumps),
  `%TEMP%\vmpdata_*.bin` (extracted VmpData blobs).
- Tools are in `G:\workspace\X1XPortal\tools\VmpNative\` and are **not committed**:
  `vmpnative.cpp/.exe` (standalone native host), `vmpin.cpp/.dll` (same host as a
  DLL injected into chrome.exe), `inject.cpp/.exe` (injector), `procscan.cpp/.exe`
  (cross-process memory scanner), `VMP_VERIFIED_HOST.md` (short note).

## 2. `field 10` and its values

`License.platform_verification_status = field 10` inside Widevine's
`SignedMessage.msg` (License) protobuf:

| value | meaning |
|---|---|
| 0 | PLATFORM_UNVERIFIED |
| 1 | PLATFORM_TAMPERED |
| 2 | PLATFORM_SOFTWARE_VERIFIED |
| 3 | PLATFORM_HARDWARE_VERIFIED |
| 4 | PLATFORM_NO_VERIFICATION |
| 5 | **PLATFORM_SECURE_STORAGE_SOFTWARE_VERIFIED** |

Observed for our host (proxy.widevine.com + tears PSSH, and MercadoPlay DRMToday):

| flow | field 10 |
|---|---|
| `VerifyCdmHost_0` not called (skipped) | 0 |
| `VerifyCdmHost_0` called with Chrome's 3 host files, normal host | 1 |
| injected host in chrome.exe, **+ code-cave trampolines** | **5** |
| Chrome's own EME (headless probe) | 5 |

## 3. Widevine CDM host API used by the native host

`widevinecdm.dll` exports used: `InitializeCdmModule_4`, `VerifyCdmHost_0`,
`CreateCdmInstance`, `GetCdmVersion`, `DeinitializeCdmModule`.

Flow: `LoadLibraryW(cdm)` → `VerifyCdmHost_0(host_files, 3)` → `InitializeCdmModule_4()`
→ `CreateCdmInstance(12,…)` (returns 0) → `CreateCdmInstance(11,"com.widevine.alpha",16,GetCdmHost,0)`
→ `Initialize(false,false,false)` (CDM vtable slot 0) → `CreateSessionAndGenerateRequest`
(slot 3) → `OnSessionMessage` → HTTP POST → `UpdateSession` (slot 5) → … .

- Host interface is `Host_11` with **19 vtable slots** (see `BuildHostVtbl` in
  `vmpnative.cpp`): Allocate, SetTimer, GetCurrentWallTime, OnInitialized,
  OnResolveKeyStatusPromise, OnResolveNewSessionPromise, OnResolvePromise,
  OnRejectPromise, OnSessionMessage, OnSessionKeysChange, OnExpirationChange,
  OnSessionClosed, SendPlatformChallenge, EnableOutputProtection,
  QueryOutputProtectionStatus, OnDeferredInitializationDone, CreateFileIO,
  RequestStorageId, ReportMetrics.
- CDM vtable: 0 Initialize, 3 CreateSessionAndGenerateRequest, 5 UpdateSession,
  8 timer-expired callback (passed to host SetTimer), 17 QueryOutputProtectionStatus,
  18 OnStorageId.
- `Initialize(allow_distinctive_identifier, allow_persistent_state, use_hw_secure_codecs)`:
  tried combos 1,0,0 / 0,1,0 / 1,1,0 → licence still field 10 = 1; 1,1,1 fails
  initialization (no HW codec).
- Host `CreateFileIO` returns nullptr in our host (no persistent storage).

### Host files

Chrome passes 3 host files (Chromium `media/cdm/cdm_host_files.cc` + `chrome/common/media/cdm_host_file_path.cc`):

1 `C:\Program Files\Google\Chrome\Application\chrome.exe` + `...\159.0.8154.113\chrome.exe.sig`
2 `...\159.0.8154.113\chrome.dll` + `...\chrome.dll.sig`
3 `...\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll` + `...\widevinecdm.dll.sig`

Each `cdm::HostFile` = {file_path, file HANDLE, sig_file HANDLE}; the CDM takes
ownership of the handles.  Signature files are Widevine VMP `FileHashes`-style
blobs; parsed flags: chrome.exe = 1 (main_exe), chrome.dll = 0, widevinecdm = 0.
VMP cert CN `widevine-vmp-codesign`, issuer `widevine-codesign-root-ca`
(valid 2017-10-13 → 2027-10-11).

`VerifyCdmHost_0` returns true immediately ("otherwise returns true as soon as
possible and processes the files asynchronously").  Known: during Verify it is
not doing the network/path work; later (after CreateSession) the CDM calls
`GetFinalPathNameByHandleW`/`QueryDosDeviceW` on host file handles (via IAT
hooks it was seen with return addresses inside the CDM's obfuscated code).
Earlier attempt: patch bool to true at several RVAs, fake GetModuleHandleW(NULL)
etc — did not change field 10.

## 4. Transport observations

- Without `VerifyCdmHost_0`: first challenge is a plain LicenseRequest
  (tears: 1722 B) with plaintext `client_id`; **no vmp_data field**; licence
  1645 B, field 10 = 0.
- After Verify: first CDM message is `SignedMessage type=4` (SERVICE_CERTIFICATE_REQUEST),
  literally `08 04` (2 B). POST → 716 B service certificate (SignedMessage type 5).
  Then a LicenseRequest SignedMessage with `encrypted_client_id` (field 8,
  EncryptedClientIdentification provider `license.widevine.com`, serial,
  encrypted_client_id, iv, encrypted_privacy_key).
  - tears, tampered: 4316 B challenge → 1645 B licence, field 10 = 1
  - tears, verified (trampoline): **4268 B** challenge → licence field 10 = 5
  - Chrome EME tears: challenge 4268 B → licence 1645 B, field 10 = 5
  - MercadoPlay DRMToday (KID 633316F3-…): service cert 710 B; challenge 4352 B
    → licence 985 B, keys in `OnSessionKeysChange` count 3, field 10 = 5 (verified host)
  - MercadoPlay before fix (tampered): licensee field 10 = 1.
- Challenge lengths track the size of the encrypted ClientIdentification
  (VmpData length differences → 48-byte ciphertext blocks).

## 5. The VMP attestation: `ClientIdentification.vmp_data` (field 7)

`ClientIdentification` (proto) fields: 1 type, 2 token (device cert), 3 client_info
(NameValue), 6 client_capabilities, 7 **vmp_data** (bytes), 8 device_credentials.
`client_info` observed NameValues: architecture_name=x86-64, company_name=Google,
model_name=ChromeCDM, platform_name=Windows, widevine_cdm_version=4.10.3112.0.

In the privacy request the ClientIdentification is encrypted; but the plaintext
serialized message exists in process memory after a request.  We dump our own
process memory for `widevine_cdm_version` and parse the serialized
`ClientIdentification` which in privacy mode begins directly at field 3
(client_info), then field 6 (capabilities), then field 7 = the VmpData bytes:

```
1a 1b 0a 11 "architecture_name" 12 06 "x86-64" ... (5 NameValues)
32 0c 08 00 10 00 18 01 20 01 28 10 70 01      <- caps
3a <varint len> <VmpData bytes>                 <- vmp_data
```

(VmpData structure from ready-dl/pywidevine's protocol; field numbers as observed)

```
message VmpData {
  repeated bytes certificates = 1;               // VMP code-signing cert (1161 B)
  repeated SignedBinaryInfo signed_binary_info = 2;
  repeated SignedBinaryInfo cdm_host_files = 3;   // not present in our CDM output
  repeated SignedBinaryInfo cdm_call_chain_files = 4;
  optional SignedBinaryInfo current_process_file = 5;
  repeated uint32 host_file_indexes = 6;
  repeated uint32 call_chain_file_indexes = 7;
  repeated uint32 current_process_file_index = 8;
}
message SignedBinaryInfo {                       // field numbers as seen
  optional string file_name = 1;
  optional uint32 certificate_index = 2;
  optional bytes binary_hash = 3;                // SHA-512 (64 B)
  optional uint32 flags = 4;                     // =1 for chrome.exe (main_exe)
  optional bytes signature = 5;                  // 256 B
  optional HashAlgorithmProto hash_algorithm = 6;
}
```

### Observed VmpData values

| case | length | entries (signed_binary_info) | field6 host_file_indexes | field7 call_chain_file_indexes | field8 curproc |
|---|---|---|---|---|---|
| Chrome's own CDM (real EME, pulled from CdmServiceBroker utility process) | 2215 | chrome.exe(flags1), chrome.dll, widevinecdm.dll | [0,1,2] | **[2,1,0]** | **0** |
| our standalone `vmpnative.exe` | 2261 | above 3 + `vmpnative.exe`, `kernel32.dll`, `ntdll.dll` (name only) | [0,1,2] | [2,3,4,5] | absent |
| inject `vmpin.dll` into chrome.exe, no trampoline | 2257 | above 3 + `vmpin.dll`, `kernel32.dll`, `ntdll.dll` | [0,1,2] | [2,3,4,5] | absent |
| **in chrome.exe + trampolines (verified)** | **2213** | only the 3 signed host files | [0,1,2] | **[2,0]** | **0** |
| standalone + LoadLibraryEx(chrome.exe) + trampolines | 2217 | 3 host files + entry with **empty** file_name | [0,1,2] | [2,0,3] | absent |

Interpretations: the call chain is the deduplicated module sequence of stack
frames (widevinecdm.dll → caller → …).  When the chain reaches the signed
`chrome.exe` (the main exe, flags=1) the server accepts; `current_process_file_index=0`
points to chrome.exe.  Any extra unsigned chain file → field 10 = 1.

## 6. Verified-host technique (the code-cave trampolines)

Injected `vmpin.dll` into a headless Chrome browser process (same `chrome.exe`,
`chrome.dll` already loaded):
`inject.exe` → `CreateProcessW(chrome.exe --headless=new --user-data-dir=… --remote-debugging-port=0 about:blank)`
→ 2.5 s → `OpenProcess` → `VirtualAllocEx` path → `CreateRemoteThread(LoadLibraryW(vmpin.dll))`.
`vmpin.dll` DllMain spawns Worker thread running the same RunHost flow
(`vmpin_log.txt`).

Then, in the loaded chrome.exe image, find a run of ≥8 0xCC bytes in an
executable section (first found: RVA 0x1004 and 0x1211 in that build) and write:

*Verify stub (21 bytes)*
```
48 83 EC 08            sub rsp,8
48 B8 imm64            mov rax, fnVerify
FF D0                  call rax
48 83 C4 08            add rsp,8
C3                     ret
```
*CreateCdmInstance stub (30 bytes)* — 5th arg is on the stack, and our extra
`sub rsp,8` / `call` shifts it, so the stub writes 0 to the would-be 5th slot
(`mov qword ptr [rsp+0x20], 0` after the sub; this is the 5th arg = nullptr):
```
48 83 EC 08                  sub rsp,8
48 C7 44 24 20 00 00 00 00   mov qword ptr [rsp+0x20], 0
48 B8 imm64                  mov rax, fnCreate
FF D0                        call rax
48 83 C4 08                  add rsp,8
C3                           ret
```
then `fnVerify = cave1; fnCreate = cave2;` (VirtualProtect → write →
FlushInstructionCache → restore).
Trampolining only `VerifyCdmHost_0` changed nothing.  Trampolining
`CreateCdmInstance` gave VmpData 2213, chain [2,0], field 8=0 → field 10 = 5.

Evidence runs (VMPN_CHSTUB=1 + inject.exe):
- proxy.widevine.com tears: 3 consecutive runs → field10 = 5 (licence 1645/1646 B)
- MercadoPlay DRMToday (via `%TEMP%\vmpn_url.txt`, `vmpn_headers.txt`,
  `vmpn_pssh.txt`): licence 985 B, OnSessionKeysChange count=3, field10 = 5.
The MercadoPlay inputs came from ChromeEmeProbe with `EME_DUMP_JSON=<file>`
(`dotnet tools\ChromeEmeProbe\bin\Release\net8.0\ChromeEmeProbe.dll`), which
uses MercadoPlayClient: search "batman" → pick → GetWebPlaybackAsync(1080) →
manifest → PSSH(s) (KIDs 633316F3… HD and 82453C8B… SD) and license URL
`https://lic.drmtoday.com/license-proxy-widevine/cenc/?specConform=true`,
header `x-dt-auth-token: <JWT>`.

`vmpin.cpp` additions for this: alternate endpoint loader (`vmpn_url.txt` →
host/path; `vmpn_headers.txt` lines "Name: Value"; `vmpn_pssh.txt` base64 PSSH),
`VMPN_CHSTUB` code-cave trampolines.  Also has `VMPN_MEMSCAN` (memory scan for
`widevine_cdm_version`, dump windows around hits → extract VmpData) and other
experiment flags.

## 7. Memory-scan technique (how VmpData was extracted)

`MemScanDump(needle, tag)` scans own committed readable memory for
`widevine_cdm_version`; dumps 0x1800 bytes before/after to
`%TEMP%\vmpnative_memscan<tag>.bin` (records: uint64 addr, uint32 len, bytes).
`%TEMP%\extract_vmpdata.py <scan> <out>` walks back from the needle to a valid
serialized field-3 start, parses fields to field 7, writes the VmpData blob.
For Chrome's real CDM: `procscan.exe <pid>` (ReadProcessMemory) run on the
`--type=utility --utility-sub-type=media.mojom.CdmServiceBroker` chrome process
while the ChromeEmeProbe held; same extraction.
(`procscan` had a bug: it fwrite'd target addresses instead of the local buffer;
fixed; need correct clamping of the window start.)

## 8. Things that did NOT work

- **Hardware breakpoint / Dr0**: self-test on our function works (DR7=0x401,
  one hit via VEH).  Armed at `widevinecdm+0x58A790` (the path-check function):
  0 hits before Verify.  Any Dr0 left armed triggers anti-debug: after
  `[host] GetCdmHost version=11` in stage `pre` the process exits (0); with
  `VMPN_SKIPVERIFY` → AV; stage `postinit` → endless loop at CDM RVA 0x24c120
  (VM dispatcher) / syscall spin at 0x2a7443.  The CDM reads DRs (obfuscated
  direct syscalls).  Conclusion: Dr0 unusable.
- **IAT hooks** for GetModuleHandleW, GetModuleFileNameW, GetFinalPathNameByHandleW,
  QueryDosDeviceW etc. (managed VmpTrace): gave path-call trace but no field-10
  change. Forging GetModuleHandleW(NULL) or GetProcAddress or forcing bool
  returns did not help.
- **In-memory VmpData patch**: after a session, patch the serialized
  ClientIdentification (contains vmp_data) / the cert-less VmpData tail copies
  to Chrome's blob → next request re-serializes old VmpData again (CDM keeps a
  source object).  (Patching was also initially buggy: our own old/new vectors
  were found by the scan; must skip own buffers.)
- Initialize flag combos (see §3).
- **LoadLibraryEx(chrome.exe, DONT_RESOLVE_DLL_REFERENCES) + trampolines in our
  own process**: works mechanically (module maps at 0x7FF785FB0000; same caves
  0x1004/0x1211), but VmpData = 2217: chain [2,0,3], entry 3 has empty name,
  no field8 → licence field 10 = **1** (still).
- Truncating the CSBT result array in the hook (return n+1 etc) did **not**
  change the VmpData → the CSBT call is apparently not the source of the
  chain list (or at least not the only one).  Still unresolved.

## 9. Trace-mechanism investigation (new goal; in progress)

CDM imports include (kernel32): `RtlCaptureStackBackTrace` (0x502),
`RtlPcToFileHeader`, `RtlLookupFunctionEntry`, `RtlVirtualUnwind`,
`RtlCaptureContext`, `RtlUnwind`, plus `GetModuleHandleW/A/ExW`,
`GetModuleFileNameW`, `VirtualQuery`, `VirtualProtect`; dbghelp only `SymFromAddr`.

### 9.1 What we hooked (native host, VMPN_STACKHOOK)

IAT-hook wrappers in the native host for: RtlCaptureStackBackTrace,
RtlPcToFileHeader, GetModuleHandleExW, VirtualQuery, RtlLookupFunctionEntry.
All installed OK (log shows “hooked import …”).  Also hooked RtlCaptureContext
(`VMPN_STACKHOOK`): it was installed OK but **never called** in the standalone
run (0 RCC log lines).

### 9.2 Standalone `vmpnative.exe` (no trampoline): one CSBT call seen

During `CreateCdmInstance(11)` after `[host] GetCdmHost version=11`:

```
[stk] CSBT#0 retcdm=0x7554c5 skip=0 cap=250 n=19
  [0] address in our hook wrapper (our exe) — artifact of hooking
  [1] 0x7554c5   (inside wrapper at 0x7554b0)
  [2] 0x72b487   (in function ~0x72b430)
  [3] 0x68bd3f   [4] 0x68bea8   [5] 0x68bd11   [6] 0x5fa41d
  [7] 0x589b25   [8] 0x590f9d   [9] 0x58a8f5   [10] 0x2a2e4b
  [11] 0x2867a1  [12] 0x2269d1  [13] 0x1d87bc  [14] 0x1d4fdf
  [15],[16] in vmpnative.exe  [17] kernel32  [18] ntdll
```

(NB: 0x58a8f5 / 0x590f9d / 0x589b25 are the region of the earlier-found
0x58a790 path-check function.)

Disassembly:

- `0x7554b0`: tiny wrapper: `sub rsp,0x28; mov r8,[rcx]; mov edx,[rcx+8];
  xor ecx,ecx; xor r9d,r9d; call [rip+0xe5881b]` (RtlCaptureStackBackTrace);
  `movzx eax,ax; … ret` — called with a struct {PVOID* frames; uint32 count}.
- caller `0x72b430` (function storing rsi=rcx): `mov [rsp+0x28], rsi;
  mov [rsp+0x30], 0xfa; lea rcx,[rsp+0x28]; call 0x7554b0;
  mov [rsi+0x7d0], rax` → i.e. frames array IS the object pointer `rsi`
  (250 slots = 0x7d0 bytes), count at +0x7d0.
- constructor `0x68bd20` (called from 0x68be00): stores vtable
  (0x79f130), then `add rcx,8; call 0x72b430`; then `mov [rsi+0x7e0],bl`
  (flag), +0x7e8 etc; 0x818-byte object.
- `0x68be00`: lazily creates a singleton (`if null: alloc 0x818; call 0x68bd20`)
  stored at a global; has reference counting and locks.
- So the “stack capture object” is a lazily-created global singleton; the
  capture happens once in this run.

### 9.3 In injected chrome.exe runs: NO hooked API is called

With `VMPN_STACKHOOK=1` in `vmpin.dll`, installed before Verify:
- in-Chrome with trampolines (verified flow): no CSBT/PFDH/GMHE/VQ/LFE calls at all.
- in-Chrome without trampolines (tampered flow): same, none.
Yet the VmpData there still has a correct [2,3,4,5] / [2,0] chain.
⇒ In the chrome.exe process the chain is computed WITHOUT the hooked imports.
Possibly a manual stack scan (e.g. reading stack memory / RBP chain) or
another API; this is the open question.

Also: truncating the CSBT result in the standalone hook did not change the
VmpData at all (still chain [2,0,3] with LoadLibrary; and unchanged otherwise).
⇒ CSBT is likely a different (telemetry?) capture, not (the only) chain source.

### 9.4 LoadLibrary(chrome.exe) in own process (first forging attempt)

`VMPN_LOADCHROME=1` in vmpnative: `LoadLibraryExW(EXE, NULL,
DONT_RESOLVE_DLL_REFERENCES=0x1)` → returns base 0x7FF785FB0000 (err 0),
executable sections + same 0x1004/0x1211 0xCC runs → installed same
trampolines.  Raw CSBT capture with hook: 17 frames ending:
`[14] CDM 0x1d4fdf; [15] 0x7ff785fb122a (cave return in mapped chrome.exe);
[16] 0x1c8` (garbage from the fake stub frame).  Result VmpData 2217:
entries chrome.exe, chrome.dll, widevinecdm.dll, + entry 3 with file_name=""
(1-byte msg `0a 00`), field7 = [2,0,3], **no field8**, licence field 10 = 1.
So the mapped chrome.exe IS recognized as a chain file (index 0) but the chain
continues into to an empty-name entry, and the server still says tampered.

### 9.5 KEY: why Chrome didn't call CSBT — GetModuleHandleW + GetProcAddress("GetHandleVerifier")

Additional IAT hooks (`VMPN_STACKHOOK`) for GetModuleHandleW and GetProcAddress
revealed the branch.  In BOTH standalone and in-Chrome runs the CDM does:

1. `GetModuleHandleW(NULL)` (ret addr cdm+0x68bcd6) → main module handle.
   standalone: vmpnative.exe base; in-Chrome: chrome.exe base 0x7FF785FB0000.
2. `GetProcAddress(hMain, "GetHandleVerifier")` (ret addr cdm+0x68bce6):
   - standalone `vmpnative.exe`: **NULL**
   - in-Chrome `chrome.exe`: **non-null** (Chrome's own export)

Disassembly (RVA):

```
68bcd0.. : call GetModuleHandleW(NULL)          -> hMain
68bce0  : call GetProcAddress(hMain,"GetHandleVerifier")  -> rax
68bce6  : test rax,rax
68bce9  : je  0x68bd02            ; NULL -> ecx=0, edx=0
68bceb  : lea rcx,[rip-0x32]      ; rcx = 0x68bcc0 = CDM's own GetHandleVerifier export
68bcf2  : cmp rax,rcx
68bcf5  : je  0x68bd08            ; equals CDM's own export -> ecx=0, edx=1
68bcf7  : call qword ptr [rip+0xf212bb]   ; slot RVA 0x79cfb8 (obfuscated ptr;
          ; file value 0x3FF301C82AC40260 at rest -> not a plain pointer)
68bcfd  : mov rcx,rax ; jmp 0x68bd04 (edx=0)
68bd02  : xor ecx,ecx ; xor edx,edx
68bd08  : xor ecx,ecx ; mov dl,1
68bd0c  : call 0x68be00           ; (rcx, edx)
```

`0x68be00(rcx, edx)` (get-or-create singleton): if `rcx != 0` →
`test rsi,rsi; jne 0x68bea8` → skips allocation and stores the pointer in the
global; **only when rcx == 0** does it allocate `0x818` bytes, call the
constructor `0x68bd20` (→ `0x72b430` → RtlCaptureStackBackTrace) and store it.

⇒ In `vmpnative.exe` the lookup returns NULL → rcx=0 → the 0x818 stack-capture
object is allocated → CSBT is called once.
⇒ In chrome.exe the lookup returns Chrome's real export → non-null branch
(through the slot 0x79cfb8) → a non-NULL pointer is handed to 0x68be00 → no
allocation → **no CSBT** (exactly what we observed).

So the RtlCaptureStackBackTrace capture is the *no-GetHandleVerifier-host
fallback*.  Chrome's own path uses chrome.exe's GetHandleVerifier export and
the chain values [2,1,0] / [2,0] / field8 are produced by that path (its
details still to be traced).  Also logged: earlier dynamic lookups
GetProcAddress: QueryDosDeviceW (cdm+0x20f5b8), FlsGetValue (0x77ff39),
OPMGetVideoOutputsFromHMONITOR (0x20f5b8), ProcessPrng (0x634616),
SetThreadDescription (0x588dfc), GdiEntry13 (0x20f5b8).
`GetModuleFileNameW` was hooked and never called.

### 9.6 Follow-up: that slot is `jmp rax`; Chrome's GetHandleVerifier is Chromium's ScopedHandleVerifier

Corrected the arithmetic: the slot used by `call [rip+0xf212bb]` at 0x68bcf7 is
**RVA 0x15acfb8**, whose runtime value is `cdm + 0x784c20`.  The bytes there are
`jmp rax` (a thunk).  So the sequence is:

```
rax = GetProcAddress(hMain, "GetHandleVerifier")     ; non-NULL in chrome.exe
cmp rax, 0x68bcc0 (CDM's own export of same name)     ; no
call slot  → jmp rax   ⇒ calls Chrome's GetHandleVerifier()   → rax = its return value
rcx = rax ; edx = 0 ; call 0x68be00                    ; store what it returned
```

Chrome's `GetHandleVerifier` is Chromium's
`base::win::internal::ScopedHandleVerifier::Get()` (base/win/scoped_handle.cc /
scoped_handle_verifier.cc) — a handle-tracking object.  When it does not exist
(our exe has no such export), the CDM creates its own 0x818-byte object
(vtable 0x79f130) whose constructor captures a 250-frame stack trace with
`RtlCaptureStackBackTrace` — the handle-verifier's stack tracking.
⇒ **That CSBT call is Chromium's handle-verifier diagnostic, not the VmpData
call-chain capture.**  Matches: truncating the array changed nothing; in
chrome.exe (export present) no CSBT at all.

New experiments (all negative so far):
- `VMPN_FAKEHV`: force `GetProcAddress("GetHandleVerifier")` to return a stub
  that returns a zero buffer.  CDM jumps to it, stores result, continues… then
  crashes at cdm+0x5fa420: code at 0x5fa410 does `call 0x68bcc0` (CDM's own
  GetHandleVerifier export) → `mov rcx,[rax]; mov r8,[rcx]; mov r9,[rip+…];
  jmp r9` — i.e. it expects a live object with a pointer at [rax] → vtable.
  A zero buffer fails.
- `VMPN_LOADCHROME` + `VMPN_FAKEMAIN`: hook GetModuleHandleW(NULL) to return
  the LoadLibraryEx'd chrome.exe base.  Then `GetProcAddress(that, "GetHandleVerifier")`
  returns the loaded chrome.exe's real export (0x7FF78608D200) and the CDM
  calls it → crash at 0x3EAE5E because the image was loaded with
  DONT_RESOLVE_DLL_REFERENCES (its imports/globals are not valid).  But this
  confirms the CDM treats an arbitrary "main module" handle the same way.

Consequence: the real question is still where `call_chain_file_indexes`
comes from.  It is not CSBT.  Candidates left: manual stack memory scan,
inline _ReturnAddress()/RBP walk, or some module-range comparison done by
the CDM's own code.

### 9.7 Stack-scan probe (chrome.dll pointer put on the stack) — negative

`VMPN_LOADCHROMEDLL`: `LoadLibraryExW(chrome.dll, LOAD_WITH_ALTERED_SEARCH_PATH=0x8)`
(plain LoadLibraryW fails err=126 without the chrome dir in the search path;
with altered search it loads fine, base e.g. 0x7FFEEECF0000).  After loading,
a `volatile uintptr_t fakeStackAddr = (uintptr_t)hcd + 0x1000;` local lives on
RunHost's stack (called right before Verify/Create).
Result: VmpData unchanged 2261, chain [2,3,4,5], entries only
vmpnative.exe/kernel32/ntdll → chrome.dll is NOT picked up from a plain stack
pointer.  So it is not a blind scan of stack memory for module-range pointers
(or those values are filtered, e.g. only real return addresses / unwound PCs).

Also inspected: `0x68bcc0` (the CDM's own exported GetHandleVerifier) is:
`if (global) return global; else GetModuleHandleW(NULL) → GetProcAddress(hMain,
"GetHandleVerifier") → … → 0x68be00(...)` and returns the global.  Later at
0x5fa410: `call 0x68bcc0` → `rax=global; rcx=[rax]; r8=[rcx]; jmp
[ __guard_dispatch_icall_fptr ]` with rcx=global, rdx=arg — a virtual call
through an object reachable from the verifier pointer.  In our VMPN_FAKEHV run
`[rax]` was 0 (zero buffer) → crash.

### 9.8 Two-level trampoline (chrome.dll → chrome.exe → CDM) chain data point

`VMPN_CHAINCD`: load chrome.dll (altered search path), find its first 0xCC cave
(0x7FFEEECF1115) and put a second trampoline there whose target is the
chrome.exe cave trampoline → fnCreate = chrome.dll cave.  Call sequence:
RunHost → [chrome.dll cave] → [chrome.exe cave] → CreateCdmInstance.

VmpData 2236 B: entries = 3 signed host files + `vmpnative.exe` (3) + empty (4);
chain = **[2,0,3,4]**  (widevinecdm.dll, chrome.exe, vmpnative.exe, empty).
Notably **chrome.dll (index 1) does NOT appear** although the call went through
its cave, and after chrome.exe the walker now surfaces vmpnative.exe (vs only
the empty entry with the single-level trampoline: chain [2,0,3] 2217 B).
Licence field 10 = 1.

So the walker sees the ad-hoc return address in chrome.exe (cave) but the
next frames are whatever its unwinding of a fake frame gives — the
intermediate cave (no unwind info / inside another function's range) is not
seen.  This suggests a real VIRTUAL UNWIND (pdata based) is being done by
the CDM internally (our hooks showed no RtlVirtualUnwind/RtlLookupFunctionEntry
import calls) or some equivalent.  More evidence that fake frames cannot
easily be walked past the way one might expect.

### 9.9 FINAL: forged verified host WITHOUT injecting — field 10 = 5

Standalone `vmpnative.exe` (our own process; no chrome process, no injection).
Environment:

```
VMPN_STACKHOOK=1     install IAT hooks (needed for the GetProcAddress hook)
VMPN_LOADCHROME=1    LoadLibraryExW(chrome.exe, NULL, DONT_RESOLVE_DLL_REFERENCES)
VMPN_CAVEIDX=5       which chrome.exe 0xCC padding run to use for the Create
                     trampoline (nc=64 runs were found). 5 / 20 / 50 gave a
                     clean chain [2,0]; 1 / 2 / 10 / 35 gave extra entries.
VMPN_PEBIMAGE=1      PEB.ImageBaseAddress = loaded chrome.exe base;
                     ProcessParameters.ImagePathName = "...\chrome.exe"
VMPN_FAKEHV=1        hook GetProcAddress("GetHandleVerifier") → FakeHandleVerifier
                     (fake Chromium ScopedHandleVerifier object, vtable = 6 stubs)
VMPN_MEMSCAN=1       (observability only)
```

Flow in `vmpnative.cpp` RunHost: LoadLibrary cdm → hooks → LoadLibraryEx chrome.exe
→ find its 0xCC caves → tramp Verify (cave 0) and Create (cave = CAVEIDX) →
patch PEB ImageBaseAddress (peb+0x10) and ImagePathName (peb->ProcessParameters
+ 0x60) → VerifyCdmHost_0 → InitializeCdmModule_4 → CreateCdmInstance(12) (0)
→ CreateCdmInstance(11) through the chrome.exe cave → Initialize → session →
challenge → POST proxy.widevine.com → UpdateSession → licence.

Result (3 consecutive runs, identical):
- VmpData **2213 B**, entries = 3 signed host files only,
  `call_chain_file_indexes = [2,0]`, `current_process_file_index = [0]`,
  **field 10 = 5** (licence 1645/1646 B).

What each piece does (from the intermediate experiments):
- chrome.exe cave trampoline (Create) → caller module = signed chrome.exe → chain
  [2,0].  The cave location matters (which pdata/unwind context the fake frame
  falls in): idx 5/20/50 → clean [2,0], others → [2,0,3] or [2,0,3,4] with an
  empty-name / vmpnative.exe tail.  Clean-chain-only (no PEB forge) = 2211 B,
  no field 8 → still field 10 = 1.
- PEB ImageBaseAddress (+ ImagePathName) forge → the CDM's "current process
  file" becomes chrome.exe → `current_process_file_index = 0` appears
  (VmpData 2213) → **server returns 5**.
- FAKEHV: after the PEB forge GetModuleHandleW(NULL) returns chrome.exe, so the
  CDM's GetProcAddress("GetHandleVerifier") finds the (unresolved) chrome.exe
  export and calling it crashes (0x3EAE5E).  Hook GetProcAddress → return our
  `FakeHandleVerifier` (object with vtable of 6 no-op methods: CloseHandle,
  StartTracking, StopTracking, Disable, OnHandleBeingClosed, GetModule) — the
  flow then completes.

⇒ The "verified host" no longer needs injection into a running Chrome.
Also ⇒ the VmpData `call_chain_file_indexes` is derived from the actual call
stack (module sequence; unwinding further past our synthetic chrome.exe frame
gives the extra empty/vmpnative entries), and `current_process_file_index`
comes from the process image (PEB) — the two things the server needs for 5.

### 9.10 Integration in the .NET application — native x1xwvforge.dll + ForgedWidevineCdm

The forgery needs direct memory work that is natural in C++ (PEB read/write via
GS, IAT patching, writing executable code caves, hand-built CDM/Host vtables).
It is not *impossible* from .NET (P/Invoke can VirtualProtect/WriteProcessMemory
and Marshal.Write the same fields), but a native DLL is the practical way and
what we did:

* `native/x1xwvforge.cpp` → built `native/x1xwvforge.dll` (x64):
  `cl /LD /O2 /EHsc /std:c++17 x1xwvforge.cpp /Fe:x1xwvforge.dll`.
  It is a complete CDM host (Host_11 19-slot vtable, cdm::Buffer, timers,
  session, Decrypt with InputBuffer_2/DecryptedBlock) + the §9.9 forge:
  LoadLibraryEx chrome.exe image, caves[0]/caves[5] trampolines, PEB
  ImageBaseAddress/ImagePathName → chrome.exe, IAT GetProcAddress hook →
  fake ScopedHandleVerifier.
  C API: `x1xwv_create(cdmPath, exe, dll, exeSig, dllSig)`,
  `x1xwv_challenge`, `x1xwv_update`, `x1xwv_decrypt`, `x1xwv_free`,
  `x1xwv_destroy`, `x1xwv_key_count`, `x1xwv_usable_key_count/…_key`,
  `x1xwv_last_error`, `x1xwv_restore_peb`.
  Log: `%TEMP%\x1xwvforge.log`.
* `X1XPortal.Cdms.WidevineForged/ForgedWidevineCdm.cs` — CDM plugin
  (`X1XPortal.Cdms.WidevineForged.dll`, copied to `plugins\cdm\`): `IWidevineCdm`
  over that DLL (Challenge / Update / Decrypt / Dispose; `UsableKeyIds`,
  `KeyCount`), plus `IWidevineKeyInventory` / `IWidevineCdmInfo`.
* `X1XPortal.Cdms.WidevineNative/` — the plain managed `ChromeWidevineCdm` +
  `ChromeCdmAbi` CDM plugin (`X1XPortal.Cdms.WidevineNative.dll`, also
  `plugins\cdm\`).  `WidevineCdmHost.TryCreate` loads `plugins\cdm\*.dll` in
  file-name order and instantiates the first `IWidevineCdm` that constructs;
  `WidevineForged` sorts before `WidevineNative`, so it is chosen whenever its
  native DLL is available.
* `X1XPortalClient.csproj` copies `native\x1xwvforge.dll` beside the exe (the
  plugin's `DllImport("x1xwvforge.dll")` resolves from the app directory).
* `MercadoPlayDashCdm` uses the optional `IWidevineKeyInventory.UsableKeyIds`
  contract (no concrete-CDM type checks).

**Important:** the PEB patch must stay in place — the CDM re-reads the process
image when it builds the licence request.  Restoring the PEB right after
Initialize made field 10 fall back to 1.  It stays forged for the process
lifetime (or until `x1xwv_restore_peb()` is called).

Tests (`tools/ForgedCdmTest`, `tools/CdmTest`):
* `dotnet run --project tools\ForgedCdmTest -c Release` →
  TryCreate → ForgedWidevineCdm; Challenge 2 B → proxy 716 B → Update →
  4268 B challenge → proxy 1646 B → Update null; KeyCount=8,
  UsableKeyIds=8; **licence field 10 = 5**; Decrypt(usable KID) → 64 B
  changed=True; Decrypt(random KID) → clean status 2 (kNoKey).  PASS.
* `tools\CdmTest.exe real` (MercadoPlay, DRMToday): keys loaded (2 rounds),
  **round 2 licence 985 B field10=5**, SD KID selected via UsableKeyIds,
  sample decrypts OK (video 82453C8B… / audio 031CFAEF…).


Reorganisation (same day, after the integration): the CDM implementations are
now **CDM plugins** under `plugins\cdm\` — `X1XPortal.Cdms.WidevineForged`
(ForgedWidevineCdm) and `X1XPortal.Cdms.WidevineNative` (ChromeWidevineCdm +
ChromeCdmAbi); `WidevineCdmHost` loads `plugins\cdm\*.dll`.  VOD/LiveTV
providers moved to `plugins\vod\`, SOCKS5 sources are now one plugin each
under `plugins\socks5\` (Geonode, ProxyScrape, TheSpeedX, VpnLat).
See the README "Plugin kinds" section.

## 10. Files / quick reference (env flags of the native tools)

`vmpnative.exe` runs standalone (stdout).  Flags (env):
`VMPN_SKIPVERIFY` (skip VerifyCdmHost_0),
`VMPN_ADI/VMPN_APS/VMPN_HW` (Initialize bools),
`VMPN_MEMSCAN` (dump windows around widevine_cdm_version → memscan files),
`VMPN_PATCHVMP` (in-memory VmpData replace experiment; reads vmpdata_ours.bin /
vmpdata_chrome_2261.bin),
`VMPN_SCAN2` (scan for "vmpnative.exe"),
`VMPN_STACKHOOK` (IAT-hook RtlCaptureStackBackTrace, RtlPcToFileHeader,
GetModuleHandleExW, VirtualQuery, RtlLookupFunctionEntry),
`VMPN_LOADCHROME` (LoadLibraryEx chrome.exe image + trampolines),
`VMPN_TRUNCCHROME` (in CSBT hook: cut array at first chrome.exe frame),
`VMPN_HWBP`, `VMPN_HWBP_STAGE` (pre/postinit), `VMPN_HWBP_ADDR` (hex or "self"),
`VMPN_HWBP_SELF`, `VMPN_WD` (watchdog prints), `VMPN_PAUSE`.

`vmpin.dll` (injected by inject.exe; logs to `%TEMP%\vmpin_log.txt`):
`VMPN_CHSTUB` (trampolines in chrome.exe code caves),
`VMPN_MEMSCAN`, `VMPN_STACKHOOK`, `VMPN_HWBP…`, etc.
Alt endpoint: `%TEMP%\vmpn_url.txt`, `%TEMP%\vmpn_headers.txt`,
`%TEMP%\vmpn_pssh.txt` (from `EME_DUMP_JSON=<file> dotnet ChromeEmeProbe.dll`).
`inject.exe` env: `VMPIN_CHROME`, `VMPIN_DLL`.

`%TEMP%\pvstat.py` prints: `len, license field10 = [...], field7=[...]`;
`%TEMP%\pb_dump.py` generic protobuf dump; `%TEMP%\extract_vmpdata.py`.

## 11. Open questions / next steps

1. **How exactly is `call_chain_file_indexes` produced?** CSBT was observed
   in the standalone host (skip=0, cap=250, singleton object, at
   CreateCdmInstance(11)), but (a) in the injected chrome.exe flow none of the
   hooked stack APIs are called, (b) truncating the CSBT array in the hook
   did not change the VmpData.
   Candidates: manual scan of stack memory / RBP chain; RtlCaptureContext +
   inline unwind; a second capture; symbol/dbghelp (only SymFromAddr imported).
2. **Forge without injection**: LoadLibraryEx(chrome.exe, DONT_RESOLVE_DLL_REFERENCES)
   + trampolines in our own process almost worked: chain [2,0,3(empty)] →
   probably need to stop the chain at chrome.exe (no trailing unnamed entry)
   and/or get `current_process_file_index` set.  Open: how the walker decides
   where to stop / how field 8 is chosen (likely the last chain file if it is
   a signed `main_exe` = chrome.exe; need to confirm).
3. If the capture is an RBP/stack scan, possible levers: shape the call stack
   (e.g. real return addresses inside the mapped chrome.exe, avoid garbage
   frame after the cave) so that the natural walk yields exactly [2,0] and
   current_process_file_index=0.
4. Alternative: patch/redirect the capture value in our own process (hook
   needed), or find the source object and alter its fields (proto is
   rebuilt each request from that source, so patching serialized copies is
   not enough).
5. A Bochs-style emulation trace was mentioned but not needed/started; the
   memory-scan approach gave the above directly.
