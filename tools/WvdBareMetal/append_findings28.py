#!/usr/bin/env python3
note = """

### Round 93 — license parse; system code 22 meaning; v=0 branch goes deeper

* License protobuf (SignedResponse f2, 960 B) fields:
   f1: 52B content_id-ish (two equal 16-byte ids + ...), f2 (9B):
     08 01 18 01 38 80e7840f  -> f1=1, f3=1, f7=31527808 (≈365 days duration)
   f3 entries: 4 KeyContainers (86,90,90,61 B) with key ids "0000000000000003",
      ...0002, ...0001, ...0000 (also "AUDIO" etc from earlier strings).
  => normal content license with ~1 year duration (start=now presumably).
* Web: Widevine "system code 22" = "The license response was rejected by the CDM.
  The server's response may be invalid or malformed for this CDM."
  (shaka-player issue 4491). exc=2/sys=0x86 (134) is the other branch.
* v=0 branch does more work (ReportMetrics 0,6,7,8,9) before reject 22; v=1 path
  rejects immediately (exc 2, sys 134). => v=0 looks like the "deeper/normal"
  path. Still rejected => license considered invalid by the CDM.
* possible causes not yet tested: wall-clock vs license times, request/response
  binding, state corrupted by forcing the optional (the real value would come
  from 0x180510db0).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
