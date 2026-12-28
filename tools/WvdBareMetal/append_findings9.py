#!/usr/bin/env python3
note = """

### Round 75 — CreateThread fake handle => InitializeCdmModule_4 completes!

* Cross-checked trace API names vs wvapi.c WI_ handlers: only 4 no-op (void)
  functions (Acquire/ReleaseSRWLockExclusive, WakeAllConditionVariable,
  GetFileType) plus CreateThread (1 call, stub returned 0=NULL) were unhandled.
* CreateThread call: a0=0, a1=0, a2=0x180589280 (start), r9=param object
  (ret=0x180588ed0 inside Chromium base::Thread-ish code; on NULL it took an
  error path checking GetLastError values 0x27a/0x27b...).
* Implemented CreateThread: write TID=2 to *lpThreadId (sarg(args,6)) and
  return a fake non-null handle (g_handles_next+=4). (Thread body not run.)
* RESULT: InitializeCdmModule_4 returned normally (no exception; rax=0x6001
  leftover), then GetCdmVersion() returned 0x1807a0300 (pointer, presumably
  wchar version string), then KDONE — kernel halts cleanly.
  => Library init path is complete: DllMain TRUE, InitializeCdmModule_4 done.
* Next: CreateCdmInstance(11,"com.widevine.alpha",16,host,0) with the CDM host
  vtable (see native/x1xwvforge.cpp for layout/semantics), then Initialize,
  CreateSession(tears PSSH), GenerateRequest, license, Update.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
