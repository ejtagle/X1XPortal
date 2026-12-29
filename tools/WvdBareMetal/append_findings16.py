#!/usr/bin/env python3
note = """

### Round 82 — anti-debug answers via correct ReturnLength; ProcessDebugObjectHandle/Flags

* (user hint) TF single-stepping is DETECTABLE (RFLAGS.TF) -> disabled TF use and
  removed the cmov code patch. Switched to the Bochs internal debugger:
  Bochs 3.1 release binaries INCLUDE the debugger (-debugger, -rc file,
  -dbglog file). Verified: `lbreak 0x1802280d3` + `c` stops there (~480 s wall:
  debugger slows emulation a lot). Commands: `r`, `x /16gx addr`, `deref addr 2`.
* Debugger confirmed previous register data; also showed the REAL epilogue at
  0x180226f07: cookie check, movaps xmm6, add rsp,0x5f8, pop rbx/rbp/rdi/rsi/
  r12/r13/r14/r15, ret. => 0x180229666 block is a VM bad-exit.
* KEY: the 5th syscall arg is at [saved_rsp+0x28] (they store it at [rsp-8]
  before `sub rsp,0x30`), not +0x50! a5b for 0x12a = 0x20fe0c = ReturnLength*.
* Writing *ReturnLength=8 (and ProcessDebugPort buf=0) => flow progressed:
  more NtQueryInformationProcess calls: class 0x1e (ProcessDebugObjectHandle,
  answer STATUS_PORT_NOT_SET=0xC0000353 + *ReturnLength=8 also needed),
  class 0x1f (ProcessDebugFlags -> 1). With generic *ReturnLength=8 for every
  class (writing 8 for 0x1e too) it advanced to 8 syscalls.
* After ProcessDebugFlags->1: no exception, but also no further output for
  600 s (log length stuck 40566) => guest spins in a loop (no syscalls).
  No SetTimer / Allocate host callbacks happened (counts 0); CreateFileIO was
  called once (client=0x31500003c360) — we return NULL for it.
* syscall.S: TF path still exists but sys_trace_on stays 0 (don't use).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
