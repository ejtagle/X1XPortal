# -*- coding: utf-8 -*-
note = """

### Round 161 — string-table structure dumped; heap VA not yet committed at this point

* At rip=0x1802abb22 (54 steps after the GetFinalPathNameByHandleW return):
  - 0x1850d5980: +0x10 = 1, +0x18 = 0x31500000 (heap VA), +0x20 = 0xfcffffff, +0x28 = ptr
    0x1815c2314; entries every 0x10 with sizes and pointers into 0x31500000.
  - 0x1850d5a00: entries with sizes 0x12/0x40/0x20/0x30/0x40/0x50 and pointers (0x181578f0c, heap).
  - 0x1fda8 (host buffer): +0x08 = ptr 0x20fa70 (stack); +0x10 = 0x104, +0x18 = 0xa (flags),
    +0x20 = ptr 0x20f768 (stack buf), +0x28 = 0xf4240; then code pointers 0x1800000e8/ef/f6/fd...
* Reading 0x31500000 fails with E14 at this point -> the heap VA is NOT yet committed/mapped when
  the GetFinalPathNameByHandleW path runs. The strings get allocated later (during hashing / privacy
  challenge). So to see the actual wide name strings we must dump after those stages, not here.
* Next: run with mailbox early, let it reach the privacy challenge, then dump 0x31500000+ and the
  table entries to find where chrome.exe/chrome.dll/widevinecdm.dll names live and why our VmpData
  entries are empty.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
