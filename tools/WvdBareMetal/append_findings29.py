#!/usr/bin/env python3
note = """

### Round 94 — optional1=1,optional2=1 => another rejection code (sys 0x0e)

* Combos tried (after longjmp, both flags engaged):
   o1=0,o2=1 -> OnRejectPromise exc=0x2 sys=0x86 (134)
   o1=0,o2=0 -> ReportMetrics 0,6,7,8,9 -> exc=0x0 sys=0x16 (22)
   o1=1,o2=1 -> exc=0x2 sys=0x0e (14); UpdateSession "returned 1"; then timer
               ctx loop up to 0x41; "after update msg count=0 len=0"; KDONE.
  => the optional booleans change the state-machine path / error code only;
     the license is rejected in every combo. o1=0/o2=0 gave the deepest path.
* Reference (native x1xwvforge) notes: timers pumped in a loop while waiting;
  promise counter 1 for CreateSession, 2 for UpdateSession (same as ours);
  Initialize(true,true,false) same; PEB patch note: the CDM re-reads the
  process image when it builds the licence request (licence field 10) - in our
  bare-metal env the PEB/Ldr info is hand-made (could this make the licence
  request fields differ from what the proxy expects?).
* Current code: forced optional1=1 optional2=1 (wvapi.c longjmp else branch).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
