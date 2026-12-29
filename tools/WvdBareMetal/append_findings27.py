#!/usr/bin/env python3
note = """

### Round 92 — forcing optional#2 (boolean) => UpdateSession RETURNS (rejected with codes)

* After the longjmp, manually set optional#2: *(u32*)(0x1815cfda8+0x10)=v,
  *(u8*)(+0x14)=1  (the value is only used as boolean: state 0x1e if !=0 else 0x1b).
* v=1: UpdateSession returned 0; then
    [host] OnRejectPromise promise=0x2 exc=0x2 sys=0x86 msglen=0
    UpdateSession returned 0x0
  (no ReportMetrics printed before it)
* v=0: [host] ReportMetrics 0,6,7,8,9 then
    [host] OnRejectPromise promise=0x2 exc=0x0 sys=0x16 msglen=0
    UpdateSession returned 0x0 ; then [host] SetTimer delay 0x3e8 ctx=0x2
* So forcing the optional makes the state machine finish (no more
  bad_optional_access) but the license is REJECTED (different codes for the two
  branches). Neither branch gives OnSessionKeysChange.
* Also parsed license_r89.bin top-level protobuf: SignedResponse f1=2,
  f2=960 bytes msg (contains 'kc16' key entries etc), f3=32 sig, f4=128,
  f7=51 ('120.9.0 Build ...'), f8=1, f9=456, f11=1 -> looks like a normal
  content license, not an error page.
* The real source of optional#2's value (0x180510db0 result, >0 = true) still
  unknown; forced hack currently in code: value=0 (wvapi.c else branch).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
