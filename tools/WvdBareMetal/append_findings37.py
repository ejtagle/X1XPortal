#!/usr/bin/env python3
note = """

### Round 102 — once-only worker stop => 2nd worker completes => privacy request (encrypted client id)!

* Found: the 2nd CreateThread (start 0x180589280 param 0x3150000740a0) was stopped
  immediately because our stop condition fired on optional1 (already 1 from the
  first worker). Added g_worker_stop_done: only the FIRST worker is stopped by
  the optional1 check.
* With that, the 2nd worker runs to completion and returns normally
  ("[thread] own-teb start returned 0x0").
* Result: after the service-cert round, the next challenge is now **0x8ec
  (2284 B)** with inner field 8 = 2032 B EncryptedClientIdentification
  ("license.widevine.com") => the PRIVACY request (encrypted client id) is
  finally produced! (was plain 1722 before).
  Inner fields: f2=60 (content id), f3=1, f4=request_time 1798516000,
  f6=22, f7=968833914, f8=2032, f9="4.10.3112.0".
* But the license returned is still 1645 B with NO field 10 (=> 0) ->
  OnRejectPromise promise=3 exc=0 sys=0x16 (22) again.
  (native: tampered->field10=1, verified->5; ours -> field10 absent/0)
* => the vmp_data we send in the encrypted client id is not valid enough
  (our RtlCaptureStackBackTrace returns 8 stack-scanned addresses; no real
  file hashes/signatures). Need valid signed_binary_info/hash data for
  platform_verification_status.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
