#!/usr/bin/env python3
note = """

### Round 74 — real stack via corrected frame parsing; VirtualAlloc/Free semantics

* VirtualAlloc(MEM_COMMIT) now only maps pages that are not present (Windows
  preserves contents of already-committed pages; our old always-new-zero-page
  could wipe metadata). VirtualFree(MEM_DECOMMIT=0x4000) now unmaps the PTEs
  (unmap_4k) so the next commit gets a fresh zero page; pte_present_4k added.
  (Did not change the current abort.)
* Boot sector read count 80 -> 96 sectors (kernel grew to 41 KB with dumps).
* Fault page dump: page 0x315000401000 is all zero (MEMSPG read had faulted
  because 0x315000400000 base page isn't committed -> removed).
* BIG DIAGNOSTIC BUG FIXED: exceptions WITHOUT error code (#BP=3, #UD=6, ...)
  push RIP,CS,RFLAGS,RSP,SS — I was using sp[5] as RSP, which for #BP was SS
  (0x10) => previous "STACK"/CODEREFS dumps for #BP were junk from address 0x10!
  exception_report now computes has_err (8,10,11,12,13,14,17,21,29) and uses
  fr = sp+1+(herr?1:0); fr[0]=RIP,fr[1]=CS,fr[2]=RFLAGS,fr[3]=RSP,fr[4]=SS;
  stk=fr[3]. CODEREFS scan prints stack qwords in 0x180000000..0x181000000.
* Real stack at the PartitionAlloc abort (0x18069d67c): STACK[0]=0xc,
  [1]=0x18059246b,[2]=0x1822d9e68,[3]=5,[4]=0x3150005ed240,[5]=0x11,[6]=0x21,
  [7]=0x315000404000,[8]=0x3e81a5ea,[9]=0x1804ebe37,[10]=0x1850d60f8,...
  CODEREFS: 0x18059246b 0x1804ebe37 0x180855420 0x1807d1e88 0x18050a880
  0x180794d98 0x180764795 0x180794e20 0x180794e3c 0x18050a600 0x18050a75d
  0x18058c080 0x18027e6d8 0x180757b81 0x1801d4cd0 ...
  call-return candidates: 0x1804ebe37->0x1805924a0, 0x180764795->0x1805924a0,
  0x18050a880->0x1804ea1e0, 0x18050a75d->0x18050a800, 0x18058c080->0x180589530,
  0x18027e6d8->0x180510db0, 0x180757b81->0x180757ba0.
  Code at 0x180592450: does `call *[0x1815acfb8]` (indirect resolved fn pointer)
  then test rax; 0x1805924a0 same style loading [0x1815be100]+0x30 -> fn ptr.
* The abort is still 0x18069d29e -> 0x18069d67b because the page-based
  PartitionRoot/self-inverted check (0x18068a600: *(page) ^ *(*page+0x3638) ==
  -1) gets a zero page.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
