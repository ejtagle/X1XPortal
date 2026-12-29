#!/usr/bin/env python3
note = """

### Round 95 — 4th combo (o1=1,o2=0) same as (1,1); challenge contents

* o1=1,o2=0 -> OnRejectPromise exc=0x2 sys=0x0e; UpdateSession "returned 1";
  timer ctx loop up to 0x41; after update msg=0; KDONE.  Identical to (1,1)
  => with opt1=1 the opt2 branch result does not matter (probably not reached).
  All 4 combos: (0,1)->0x86, (0,0)->sys22 deepest, (1,1)/(1,0)->0xe.
* Challenge (1722 B) top-level: f1=1, f2=1564, f3=128 (sig), f9=20
  (00000001 00000014 0005 0010 24a542e8 a125a610...).
  ASCII strings inside: architecture_name x86-64, company_name Google,
  model_name ChromeCDM, platform_name Windows, widevine_cdm_version
  4.10.3112.02, content ids widevine_test/2015_tears...
  => client info is the standard ChromeCDM; no image filename leaked.
  No literal request_time varint (1798515xxx) found in the challenge.
* License response f9 (456 B) starts 00000002 000001c8 ... (type 2, len).
* Reference PatchPeb (PEB+0x10 ImageBase->chrome.exe; ProcessParameters+0x60
  ImagePathName) affected "licence field 10" on the native harness; our PEB
  has ImageBase=0x180000000 (the CDM) only, no ProcessParameters.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
