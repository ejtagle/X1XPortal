#!/usr/bin/env python3
note = """

### Round 82b — after ReturnLength fix: many anti-debug syscalls answered, reaches abort path

* ReturnLength=4 for class 0x1f (kept generic 8 before + override 4) fixed
  the invalid-state spin. More syscalls followed:
   - 0x19e: NtSetInformationThread(-2, 0x11 ThreadHideFromDebugger, 0, 0) -> 0
   - 0x12c: NtQueryInformationThread(-2, 0x11, buf, 1, retlen*) -> we write
     buf=1 and *retlen=1.
   - more 0x12a class 0x1f x2, class 7; 0xb7 with NEW args:
     a1=-2 a2=0x20c780 (buffer) a3=0x40 a4=0xaaaa... (we zero 0x100 bytes);
     0x147 (a1=0x23) again.
   - 15 syscalls total.
* Then the code called: GetModuleHandleW, Enter/LeaveCriticalSection,
  GetModuleHandleExW, GetProcAddress("CorExitProcess") -> 0 (unknown),
  ExitProcess(3) -> then int3 at 0x180763298 -> #BP (RIP reported 0x180763299).
  => CRT abort path (ExitProcess(3)) after some check failed.
* Also earlier in this call chain: more 0x12a class 0x1f calls (returned 1),
  class 7 etc.
* TF stays off (sys_trace_on=0 in handler). Bochs debugger available for
  non-detectable breakpoints (slow ~480 s to reach the post-syscall point).
* syscall_dispatch 0x12a now prints G690 (global 0x1807aa690; still 0 at each
  call). We found the invalid-state spin came from a computed state
  (0x18028acc4..0x18028acdd: imul ecx,ecx,0x77; add 0x252f; and 0x7f).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
