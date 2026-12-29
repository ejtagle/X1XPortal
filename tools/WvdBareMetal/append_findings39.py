#!/usr/bin/env python3
note = """

### Round 104 — native VmpData blobs exist in %TEMP%

* Found in %TEMP%: vmpdata_chrome_real.bin 2215 B, vmpdata_chstub.bin 2213 B,
  vmpdata_chrome_full.bin 2261 B, vmpdata_after_patch.bin 2261 B,
  vmpdata_chaincd.bin 2236 B, vmpdata_chrome_2261.bin 1097 B,
  vmpdata_fakehv.bin 2217 B ... (plus extract_vmpdata.py, sumvmp.py etc).
  These are the plaintext VmpData attestation blobs captured from native
  verified-host runs (per VMP_FINDINGS: 2213 B = verified with trampolines).
* Our bare-metal CDM's encrypted client id (field 8, 2032 B) -> server returns
  licence with field 10 = 0 (not verified) -> CDM rejects sys22.
* Possible (hard) next steps: influence the vmp_data the CDM builds (it evidently
  doesn't read host files: no ReadFile calls), or find where the plaintext
  ClientIdentification sits in memory after the request and patch its vmp_data,
  or make the host-file handles/file content flow work so real SignedBinaryInfo
  is produced.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
