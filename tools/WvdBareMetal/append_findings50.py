# -*- coding: utf-8 -*-
note = """

### Round 157 — VM trace after GetFinalPathNameByHandleW; observed state transitions

* Set Z0,0x1802aa8ab,1 (the instruction right after the GetFinalPathNameByHandleW call) and stepped.
* At the hit: rax=0x4a (=74 = the NT path length we return), [rsp+0x58]=0x4a, then cmovel sets
  eax=0x96 (state 150) since ax!=0 -> jmp dispatcher 0x1802aa340.
* Dispatcher: cmp eax,0xa0; mov ecx,[0x1807ae994]; add ecx,eax; cmp ecx,0x9f; ja loop;
  movslq (%r15,%rcx,4),%rax; add r15,rax; jmp *rax   (r15 = jump-table base).
* Trace of the next states: 0x96 -> state 0x90 (via 0x1802aafe2/0x1802ab006) -> state 0x4b ->
  call into 0x180755ef0 (a helper) -> ... then 0x180592450. rsi changes across states
  (0xcbaefb01 -> 0x273728b1), rdi goes 0x2003000 (PEB Ldr) -> 0x20fcc0.
* The NT path we return (len 74) is accepted (ax!=0 branch). No obvious name assignment visible in
  the first ~60 steps; the module-name handling must be further along this state machine or in a
  different function. Next: continue stepping past step 59 (into 0x180592450) and watch where the
  wide path/name strings get copied, or set breakpoints at the string-copy helpers used later.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
