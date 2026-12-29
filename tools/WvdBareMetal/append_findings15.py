#!/usr/bin/env python3
note = """

### Round 81 — dispatch table decoded; branch forcing both ways hits bad exits

* Dispatcher at 0x1802272a0: idx = *(u32*)0x1807a51a0 + eax = eax (global is 0);
  table base rsi=0x1807a51a4 (file rva 0x7a51a4), 32-bit relative entries,
  limit 0x14c. state 0x12f -> 0x180229666 (the bare pop rbp;pop rsi;ret epilogue).
  other: state 0x2c -> 0x180227b80, state 9 -> 0x18022b13b, 0x10c -> 0x180229aac.
* #DB AT_CMP register dump at 0x1802280d3: rcx=0xe8e2cf3a, rdx=0x1fdd,
  rax=0x1802280ca. rdx&0x1ff=0x1dd -> (0x10c-0x1dd)&0x1ff = 0x12f (NONZERO path
  taken; cmovne kept eax=0x10c). If [rsp+0x148]==0 -> eax=9 ->
  (9-0x1dd)&0x1ff=0x2c -> 0x180227b80.
* Function prologue 0x180226e30: push r15,r14,r13,r12,rsi,rdi,rbp,rbx;
  sub rsp,0x5f8; movaps xmm6,0x5e0(rsp) ... total frame 0x638, E=0x20fea8.
  => the 0x180229666 epilogue is NOT this function's real epilogue =>
  it is a VM bad-exit block (rsp is still the big-frame base 0x20f870).
* Experiment: patched cmov at 0x1802280e6 (0f 44 c1 -> 89 c8 90) to force the
  zero branch (code-byte patch in kernel before CreateSession). Result: flow
  went further but ended in another bad exit: #UD RIP=0xb, RSP=0x20f898
  (0x20f870+0x28), rax=0x180227a2e, r8=0x20fea8 (E!), rsi=0x1807a51a4,
  rdi=rbp=0x18022a478, r12=0x315000080040, r15=0x180001000.
  => forced-zero branch also ends at a small-number RIP -> both branches
  reach VM bad exits in our environment. Patch reverted; TF trace off.
* AT_CMP print added in db_handler (when tracing on).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
