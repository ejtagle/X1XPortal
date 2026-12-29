#!/usr/bin/env python3
note = """

### Round 103 — what platform_verification_status needs (feasibility notes)

* Host files present: C:\\Program Files\\Google\\Chrome\\Application\\159.0.8154.113
  chrome.dll 319,271,064 B, chrome.exe 4,819,096 B (also top-level chrome.exe),
  chrome.dll.sig / chrome.exe.sig / widevinecdm.dll.sig = 1427 B each.
  The VMP attestation (VmpData signed_binary_info) needs SHA-512 hashes +
  signatures of these binaries -> reading/hashing a 319 MB chrome.dll in the
  bare-metal harness (67 MB disk image, 512 MB RAM) is impractical.
* No saved VmpData blob found under tools/VmpNative (only sources/exes).
  VMP_FINDINGS describes the verified-host VmpData (2213 B) etc.
* So we have reached the point where the privacy request (encrypted client id)
  is produced (2284 B challenge), but its client id carries no valid vmp_data
  -> licence field 10 = 0 -> CDM rejects (exc 0 sys 22 = 0x16).
  Next options: (a) find/embed a valid VmpData blob from native verified runs,
  (b) special-case the vmp_data build, (c) hash/sign only what is needed
  (likely all three files) - hard in bare-metal.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
