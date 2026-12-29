#!/usr/bin/env python3
note = """

### Round 89 — license mailbox works: proxy 200, UpdateSession, timer interactions

* Kernel mailbox: after CHALLENGE_HEX print, poll ATA LBA 50000 for magic
  "WVMBOX01" + u32 len + u32 seq; read len bytes from LBA 50000 (16-byte hdr),
  then win_call6(vt[5], cdm, promise=2, sess_ptr, sess_len, resp_ptr, len).
  host_get_session_ptr/len = captured OnResolveNewSessionPromise (len 0x20).
* tools/WvdBareMetal/mailbox.py: reads E9 log; IMPORTANT wait for
  'waiting for license mailbox' marker (else CHALLENGE_HEX line is partial!),
  bytes.fromhex challenge -> POST https://proxy.widevine.com/proxy
  (Content-Type application/octet-stream) -> HTTP 200, 1645 bytes license
  (080212c007...) -> write mailbox (content first with magic zeroed, then magic)
  -> wait for 'UpdateSession returned' (up to 180 s).
* Kernel size: mailbox code pushed kernel.bin to 66880 > 65536 boot limit.
  Tried bootsector 192 sectors: FAILED (BX 16-bit offset wraps; added 'add es,
  0x1000 on carry' but a chunk crossing the 64K boundary kills the BIOS read;
  even 144 hangs at S1). Reverted bootsector to 128. Shrunk kernel:
  db_handler -> no-op (TF trace removed; saved ~1.2 KB), removed OPT= and
  G690= prints. Now 64944 B (127 sectors).
* Flow: challenge 1722 -> POST 200 (1645 bytes) -> mailbox -> "calling
  UpdateSession promise=2" -> host SetTimer(delay 0x3e8, ctx=1) ...
* Experiments with timers:
   - deferred (store timer; host_pump only after UpdateSession): CDM keeps
     making API calls after SetTimer (VirtualAlloc, locks); "UpdateSession
     returned" never appeared in 180 s.
   - immediate TimerExpired inside SetTimer: endless re-arm loop (ctx 1..398).
   - advancing g_now_ms by delay: still looped.
   - pump at top of wv_dispatch (wv_timer_pump: if g_ntimers && !pumping ->
     host_pump() which does g_now_ms += 500 and calls vtbl[8] for due timers):
     TimerExpired fires -> CDM re-arms new ctx -> loop ctx 1..0x27 -> then
     #BP 0x180763299 = bad_optional_access again (rsi=0x1807a0998).
   - RE-ENTRANCY BUG: wv_args global overwritten by nested wv_dispatch calls
     -> after SetTimer ctx2 a VirtualAlloc got garbage args (a0=0x1850d5a00
     a1=6 a2=0x600006) -> #PF 0x18068b5f8 CR2=0x3150004940b0. FIXED: wv_dispatch
     copies args[0..4] to a local array at entry. After fix: no crash, loop
     continues then same bad_optional_access abort.
   - No OnSessionKeysChange / OnResolvePromise ever fired.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
