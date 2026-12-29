#!/usr/bin/env python3
note = """

### Round 88 — MILESTONE: challenge obtained (OnSessionMessage 0x6ba bytes)

* OPTD dump at trap showed the worker DID engage optional 0x1815cfda8 before
  trapping: qword[1]=0x0000000100000000 (engaged byte 0xc=1, payload 0),
  plus qword[3]=0x6004, qword[5]=0x6008 handles set.
* Solution: setjmp/longjmp escape. New wvjmp.S (wv_setjmp/wv_longjmp), linked
  into kernel.bin. In CreateThread own-TEB branch: wv_setjmp(g_tjbuf)==0 ->
  switch GS_BASE to teb2, g_in_worker=1, win_call3(start,param), on return
  restore; else (longjmp) restore GS_BASE from g_thr_oldgs, print
  "[thread] worker stopped after engaging optional".
  wv_dispatch top: if (g_in_worker && g_worker_stop_on_opt &&
  *(u8*)(0x1815cfda8+0xc)==1) { g_in_worker=0; wv_longjmp(g_tjbuf,1); }
  => worker runs until optional engaged, then we jump out of it.
* After that flow continues: InitializeCdmModule_4 returns 0x6001,
  CreateCdmInstance OK, OnInitialized, CreateFileIO, RequestStorageId v0
  -> now implemented (case 17): win_call4(g_cdm_vtbl[18], g_cdm, version,
  sid16, 16), sid="x1xwv-storage-1!".
* RESULT (300 s run): no exception; host calls:
  OnResolveNewSessionPromise promise=1 len=0x20 (session id)
  OnSessionMessage type=0 len=0x6ba (1722-byte challenge)  [CHALLENGE_HEX printed]
  ReportMetrics 0x0a; SetStorageId returned; KDONE.
  26 syscalls. challenge saved to tools/WvdBareMetal/challenge_r88.hex
  prefix: 0801129c0c0abe0b0801129e0a0adc0208021210751ad96f99716b383bda645272...
* Next: POST challenge (application/octet-stream) to https://proxy.widevine.com/proxy,
  get license response, feed it into the same running CDM via UpdateSession
  (vtbl[5]) — needs a host<->guest mailbox (e.g. disk sector polled by kernel).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
