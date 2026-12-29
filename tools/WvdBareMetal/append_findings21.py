#!/usr/bin/env python3
note = """

### Round 86 — both thread workarounds hit the same trap 0x18069d67c

* Deferred thread run: queue CreateThread start/param (g_thr_fn[8]) and call
  wv_run_pending_thread() from kernel_main right AFTER InitializeCdmModule_4
  returns (flag wv_run_deferred_threads). Result: same #BP at 0x18069d67c
  (RSP 0x20f510), 0 syscalls. => not a timing issue.
* The trap: 0x18069d240 (heap/segment metadata walk) calls 0x18068a600(rbx)
  which does: rcx&=~0xfff; rax=*(rcx); rax^=*(rax+0x3638); return rax==-1.
  If 0 -> int3 at 0x18069d67b. (jump site 0x18069d29e je).
  REGS at trap: rcx=0x315000601000, rbx=0x315000601020, rdi=0x315000604000,
  rsi=0, rbp=0x11, r8=0x180784c20, r9=0x18264aa70, r14=0x315000600000.
* Forced optional-engage experiment: NOP the `jne` at 0x18027e6b0 (75 38) so
  that after al=1 (thread handle ok) it falls into the store block anyway:
  calls 0x180510ae0 -> store [obj+8]=0x100000000|eax; 0x18058c040(&obj+0x18);
  0x180510db0 -> [obj+0x10]=...; 0x18058c040(&obj+0x28).
  Result: Initialize proceeded (CreateEventW etc.) but again #BP at 0x18069d67c
  with CODEREFS chain including 0x180027e6d8 / 0x18058c080 / 0x18050a75d
  => the trap is inside the engage path too.
* Patch reverted (baseline restored); wv_run_deferred_threads=0.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
