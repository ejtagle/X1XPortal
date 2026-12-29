#!/usr/bin/env python3
note = """

### Round 107 — plan note (context budget nearly exhausted)

* State: VerifyCdmHost_0 path works; after worker#2 completes the CDM emits the
  privacy LicenseRequest (2284 B, inner f8 = 2032 B EncryptedClientIdentification);
  licence field 10 = 0 -> OnRejectPromise exc=0 sys=0x16 (22).
* Next concrete idea: in the bare-metal guest, scan memory (after the challenge
  is built / on the OnSessionMessage callback) for the plaintext ClientIdentification
  (search for "widevine_cdm_version" string) -> parse it to check whether a
  vmp_data field (7) is present and what it contains. Native VMP_FINDINGS says
  the plaintext serialized ClientIdentification exists in process memory after
  a request.
  If vmp_data is missing/invalid: consider patching that plaintext buffer's
  vmp_data with the native verified blob (vmpdata_chstub.bin 2213 B) before the
  CDM encrypts it, or find which API result the CDM uses to decide to include
  the signed binary info.
* All code/findings committed up to 0b582fd; goal remains active.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
