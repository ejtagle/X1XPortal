# -*- coding: utf-8 -*-
note = """

### Round 160 — string-table memory dumped at the GetFinalPathNameByHandleW return

* Dumped guest memory at the breakpoint right after the call (rip=0x1802aa8ab):
  - 0x1850d5940: a vector-like object; +0x00 = ptr 0x1850d5980; +0x50 = 1; +0x58 = 0x31500000 (heap VA);
    +0x60 = 0xfcffffff (=-4?); +0x68 = ptr 0x1815c2314... ; entries every 0x10 bytes with sizes
    (0x12=18, 0x40=64, ...) and pointers into 0x31500000 heap.
  - 0x1850d5980: same structure shifted; +0x10 = 1, +0x18 = 0x31500000, +0x20 = 0xfcffffff, ...
  - 0x1850d5a00: entries with sizes 0x12/0x40/0x20/0x30/0x40/0x50 and pointers (0x181578f0c, heap).
  - 0x1fda8 (host buffer): +0x00 = 0x70000001? actually 01700000... = bytes; +0x08 = ptr 0x20fa70 (stack);
    +0x10 = 0x104, +0x18 = 0xa (flags), +0x20 = ptr 0x20f768 (stack buf), +0x28 = 0xf4240; then a table of
    code pointers 0x1800000e8/0x1800000ef/... (these are the per-host-file record pointers).
* The heap VA 0x31500000 region holds the actual wide strings. Next: dump 0x31500000+ to see the
  name strings and confirm which entries are empty.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
