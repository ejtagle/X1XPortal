# -*- coding: utf-8 -*-
note = """

### Round 159 — string-table walk traced into kernel memcpy (wv_thunk_0) and host buffer

* Continued stepping past 0x180696c43. The helper at 0x180696b70 reads a global string-vector
  object at 0x1850d5940 (rsi=0x1850d5980), computes an index via bsrq/xor/rol with bounds
  (cmpq $0x101,%r14 / cmpw $0x6e,%di), then at 0x180696db1+ loads rax=0x1b0 and rcx=0x1850d5a00.
* Then it calls into the kernel thunk area: rip 0x19cb1..0x19fd8 (these are wv_thunk_N / ext stubs;
  wv_thunk_0 = 0x19380, so 0x19cb1 is ~thunk_? region) and finally 0x16530.. which is inside
  kernel_main's neighbourhood (kernel linked at 0x10000; exception_report=0x10170, kernel_main=0x122b0).
* rsi transitions: 0x1850d5980 -> 0x1fda8 (a host buffer) and rdi=0x97. rcx stays 0x1850d5a00.
* So the CDM copies name strings from its internal table (0x1850d5980/0x1850d5a00) into host
  buffers via kernel helpers. The wide names ARE being produced in this path — yet our VmpData
  entries still show empty file_name, so the copy source (the table at 0x1850d5980) must be empty
  or not yet filled at this point. Next: dump memory at 0x1850d5980/0x1850d5a00 during a run to see
  what the table holds, and find where it gets populated (likely from the GetFinalPathNameByHandleW
  result or the module list).
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
