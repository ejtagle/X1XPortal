#!/usr/bin/env python3
note = """

### Round 106 — native VmpData blob structure (vmpdata_chstub.bin 2213 B)

  f1  1161 B  VMP code-signing certificate (X.509, CN widevine-codesign...)
  f2  341 B   SignedBinaryInfo chrome.exe
  f2  341 B   SignedBinaryInfo chrome.dll
  f2  346 B   SignedBinaryInfo widevinecdm.dll
       (each: file_name, certificate_index=0, binary_hash 64 B SHA-512,
        flags, signature 256 B ...)
  f6  [0,1,2] host_file_indexes (varints)
  f7  [2,0]   call_chain_file_indexes
  f8  0       current_process_file_index
* So to get field 10 = 5 the CDM's vmp_data must carry these 3 real
  SignedBinaryInfo (hashes/signatures) for the chrome install files.
* Our CDM's vmp_data evidently lacks them (field 10 = 0), even though it now
  produces the encrypted-client-id privacy request (after worker2 completes).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
