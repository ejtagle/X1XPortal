

## WVD-EXTRACTION GOAL — Round 1: bare-metal post-signing memory capture (negative result)

New goal: extract a valid pywidevine `.wvd` (device RSA private key + ClientIdentification)
from Google's widevinecdm.dll, for open-source drop-in CDMs.

### Tooling built this round
- `tools/WvdExtract/find_rsa_in_dump.py` — scans an ELF-core/raw guest-memory dump for
  RSA-1024 private keys. Anchors on the PKCS#1 DER signature (version-0 + 1024-bit modulus
  header `02 01 00 02 81 81 00`), parses all 9 INTEGERs, and validates mathematically
  (p*q==n and pow(pow(65537,d,n),e,n)==65537). Also a loose n-header anchor + e=65537
  context fallback. Validated by `test_find_rsa.py` (PKCS#1 embedded, offset-0, PKCS#8-wrapped,
  random-data-negative all PASS; RSA-2048 correctly not matched by the 1024 anchor).
- `tools/WvdBareMetal/capture_key.py` — waits for the bare-metal CDM to reach the post-signing
  mailbox-wait pause (E9 marker "waiting for license mailbox"), stops the VM via the QEMU
  monitor, and dumps all guest physical RAM with `dump-guest-memory`.
- `sanity_dump.py`, `cluster_map.py` — dump validation + high-entropy region mapping.

### Capture + analysis
- Ran the bare-metal kernel under QEMU (tcg, 512MB) with E9 + gdbstub + telnet monitor.
  The CDM completed VerifyCdmHost_0 -> InitializeCdmModule_4 -> CreateCdmInstance ->
  CreateSession (signs the LicenseRequest with the device key) -> emitted CHALLENGE_HEX, then
  spun in the mailbox-wait loop. Captured at that pause: **memdump.bin = 528 MB ELF64 ET_CORE**
  (full guest physical RAM; PT_LOAD covers 0xc0000..~0x20004000, vaddr==paddr).
- `find_rsa_in_dump.py memdump.bin` -> **TOTAL valid RSA private keys found: 0.** The e=65537
  hits are all x86-code/bitmap coincidences. No plaintext RSA-1024 key in DER or raw form.
- Pipeline sanity (so the negative result is trustworthy): Google service-cert serial
  `1705b917` FOUND @0x1c4a1ca2; "widevine"/"Widevine" strings FOUND; plaintext client_id
  provider marker (`3a16 license.widevine.com`) NOT found (matches round 44).
- Entropy: only two contiguous high-entropy runs >=8KB — ~60KB each @0x047a2c00 and
  @0x107a1800, flat byte histogram (encrypted/random, not structured white-box tables).

### Conclusion (round 1)
The device private key is NOT present as extractable plaintext in post-signing guest RAM —
corroborating round 44's exhaustive in-process negative result. The key is therefore either
(a) transient (materialized only inside the RSA modexp during CreateSession, then cleared),
(b) white-box/hardened, or (c) stored encrypted with a scheme/key we don't have. The two ~60KB
high-entropy blobs are candidate encrypted material but unidentifiable without the scheme.

### Next-step options (effort / likelihood)
1. Capture DURING signing (kernel mod to pause inside CreateSession, or watchpoints) — tests
   hypothesis (a). Hard to time/address; only helps if transient (not white-box).
2. Static RE of the RSA-sign consumer in widevinecdm.dll to learn the key format/storage —
   the user's suggested angle; very high effort (232MB obfuscated/virtualized disasm).
3. Try the older Firefox CDM 4.10.2557.0 (12.4MB) — older builds may be less hardened.
4. Investigate whether the .wvd is obtained via a provisioning procedure (generate keypair +
   get cert from Widevine CA) rather than extracting an existing protected key.
