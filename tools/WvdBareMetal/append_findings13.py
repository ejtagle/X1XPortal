#!/usr/bin/env python3
note = """

### Round 79 — after ProcessDebugPort: #PF RIP=6 hints (unresolved)

* Experiment: return 0xC0000001 for syscall 0x12a (after writing the buffer).
  r8 at fault changed (0x1a -> 0x18) => the status IS consumed, but the same
  #PF at RIP=6 CR2=0xaa654914 happens. Reverted to return 0.
* LOWMEM dump: low memory 0x8.. contains the f000ff53-pattern table (the same
  bytes that looked like "stack garbage" earlier were actually this low-mem
  table read by a bogus pointer!). 
* RIPBYTES at 6: dc 01 53 ff 00 f0 53 ff ...  -> x87 memory op using rcx
  (0xaa654914) => explains #PF CR2 -> so execution really did reach address 6.
* [rsp-8] (0x20f880, "STK-8") = 0 not 6 => the epilogue `pop rbp; pop rsi;
  retq` at 0x180229666-0x180229671 ret target isn't 6 -> ret hypothesis dead.
  Fault stack from 0x20f888: 9 zeros, then 0xc81e20e500000000..., 0x20f8f0=1,
  0x20f8f8=0x315000080000, 0x20f900=0x1850d5af8, ...
* Still stuck at the #PF right after syscall 0x12a inside CreateSession.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
