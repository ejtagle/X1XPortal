#!/usr/bin/env python3
note = """

### Round 85 — why optional 0x1815cfda8 stays empty: the worker thread never runs

* 0x18027e680 (called from InitializeCdmModule_4 with obj=0x1815cfda8) does:
    call 0x180588e20(rcx=0, rdx=obj, r8=&obj+0x38, r9=2)
    mov [obj+0x40], al ; test al,al ; jne skip
    (if al==0: stores at obj+8 = 0x100000000|eax -> engaged byte 0xc=1 etc.)
  -> 0x180588e20 IS the thread-creation wrapper: IAT 0x15ad938 = CreateThread
     (rdx=stacksize 0, r8=0x180589280 start, r9=rsi param struct `{obj,1,2,0}`),
    0x15ada90=GetLastError. Return al = (handle != 0) via setne.
  => because our fake CreateThread "succeeds", al=1 and the optional-store block
     is SKIPPED. In real Windows the created worker thread must fill/engage it
     asynchronously (we have no scheduler -> thread never runs -> optional empty
     -> bad_optional_access later).
* Worker: 0x180589280 (param=0x315000064000 = {objptr,1,2,0}). It calls
  GetCurrentProcess/GetCurrentThread -> DuplicateHandle -> locks/conditions,
  VirtualAlloc/VirtualFree ... large amount of work.
* Experiment: in WI_CreateThread handler run the start routine synchronously:
  win_call3(start,param,0,0). Result: it runs a lot (VirtualAlloc etc) then
  #BP (int3 at 0x18069d67b, followed by ud2 = unreachable trap), RIP reported
  0x18069d67c, RFLAGS=0x46, RSP=0x20f310, rax=0 rbx=0x315000601020
  rcx=0x315000601000 rdi=0x315000604000 rbp=0x11 r8=0x180784c20 r9=0x18264aa70
  r14=0x315000600000. 0 syscalls (still inside InitializeCdmModule_4).
* Added `static int g_run_thread_sync = 0;` flag (default OFF) around the
  synchronous run (experimental).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
