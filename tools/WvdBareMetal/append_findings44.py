# -*- coding: utf-8 -*-
note = """

### Round 151 — QEMU gdbstub watchpoint: CDM never reads HostFile.file_path strings

* Added temporary QDDin logging: QueryDosDeviceW is called with "C:", "D:", "E:" .. sequentially
  (26 drive letters x 3). Our C:-only success logic is correct.
* Built a small GDB-RSP client in Python (gtest.py/gstate.py/gwatch6.py) against QEMU:
    qemu ... -S -gdb tcp::12345
  (port 1234 is taken by an unrelated llama-server!). Handshake: qSupported -> PacketSize=...;
  ? -> T05core:01; Z4,<addr>,<len> -> OK; c; stop reply T05thread...;awatch:<addr>; then g
  (16-byte hex chunks, LITTLE-ENDIAN: rip=chunk16, rsp=chunk7), m<hex addr>,<len> reads bytes.
* Watchpoint Z4,0x1f900200,0x220 (the HostFile wide-path buffer) from reset:
  236 hits, ALL in the kernel (rip 0x138a8..0x139b9, the loop writing the strings). After the last
  hit (t=11.2 s) the VM ran through VerifyCdmHost_0, the whole 34750-ReadFile hashing, CreateSession,
  0804 -> service cert -> 4268 privacy challenge -> license... and NO further watchpoint hit.
  => the CDM never reads the HostFile.file_path wide strings at all. So file_name cannot come from
  those strings — it must be derived from the GetFinalPathNameByHandleW result (our stub gives
  "\\\\?\\C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe" etc, still yields empty names).
* Ran into a stale-mailbox trap: if mailbox.py is started AFTER the guest reached the mailbox wait,
  the guest reads the PREVIOUS run's mailbox (here len=0x66d=1645 license from round1) -> UpdateSession
  with garbage -> after update msg count=1 -> KDONE, no privacy challenge. Always start mailbox.py
  early (before the guest finishes hashing / before it enters the wait loop; it clears LBA50000 anyway).
* The gdbstub run with proper early mailbox reproduced the usual result: 4268 challenge, field10=1,
  OnRejectPromise p3 exc0 sys0x16.
* Possible next steps: breakpoint on GetFinalPathNameByHandleW (ext id 1000+?) return to find the caller
  and single-step its name handling; or check why the returned path is not accepted.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
