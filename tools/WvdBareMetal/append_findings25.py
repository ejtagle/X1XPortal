#!/usr/bin/env python3
note = """

### Round 90 — bad_optional_access after UpdateSession is the SECOND optional field

* CODEREFS of the abort: ... 0x1801e5e90 0x18027e62b ... => the throwing value()
  is 0x18027e600 (not 0x18027e5d0): it checks byte at +0x14 and returns dword
  at +0x10. So abort = optional field #2 of object 0x1815cfda8 (+0x10/+0x14)
  is EMPTY (the worker only engaged #1: +0xc=1 value 0).
* Tried setting g_wall_base to the real current epoch (1798515000, 2026-12-29)
  -> same timer loop (ctx to 0x27) then same abort. Wall time not the cause.
* Tried engaging #2 after the longjmp: call 0x18058c040(0x1815cfda8+0x18),
  win_call3(0x180510db0) -> store 0x100000000|eax at +0x10, then
  0x18058c040(0x1815cfda8+0x28). Result: no "v2=" print; flow went into
  SetEvent/locks/VirtualAlloc... then the old heap trap 0x18069d67c again.
  (the 0x18058c040(+0x18) call leads down the worker-like path). Hack reverted.
* kernel 65120 B (128 sectors <= 65536).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
