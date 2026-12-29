# -*- coding: utf-8 -*-
note = """

### Round 152 — breakpoint at GetFinalPathNameByHandleW: called with VOLUME_NAME_NT|FILE_NAME_OPENED (0xa)

* Symbol recovery: linked the same objects via linker_elf.ld (OUTPUT_FORMAT elf64-x86-64) -> kernel_dbg.elf ->
  llvm-nm: wv_dispatch=0x16480, wv_ext_common=0x1b1f3, wv_thunk_48=0x19650.
* QEMU gdbstub Z0,0x1b1f3,1 (ext thunk) -> hit at rip=0x1b1f3:
    rcx=0x7001 (handle), rdx=0x20fa80 (buf), r8=0x104 (cch), r9=0xa (flags!)
    [rsp]=0x1802aa8ab  (CDM caller, after the GetFinalPathNameByHandleW call)
  (NOTE: after a breakpoint stop, continuing with plain c re-hits the same PC; must
   z0 remove -> s single-step -> re-add -> c, or gdbstub keeps stopping there.)
* Flags 0xa = VOLUME_NAME_NT (2) | FILE_NAME_OPENED (8): Windows returns an NT device path
  like "\\Device\\HarddiskVolume2\\Program Files\\...\\chrome.exe", NOT "\\\\?\\C:\\...".
  We always returned the DOS/\\?\ path (ignored args[3]). Implemented in wvapi.c: if flags&2,
  prefix "\\Device\\HarddiskVolume2" + (p+6) [p starts with "\\\\?\\C:\\"].
  Log now shows: -> \\Device\\HarddiskVolume2\\Program Files\\Google\\Chrome\\Application\\chrome.exe
* Rebuilt (kernel 65008 B) and ran full QEMU flow: challenge still 4268; scanhit_nt.bin (CID dump)
  VmpData 2209 B IDENTICAL to before: 3 signed entries file_name STILL EMPTY, chain [3,4], no f8;
  license field10=1; OnRejectPromise p3 exc0 sys0x16.
  => the VOLUME_NAME_NT path was not what was missing either (or not alone).
* Disassembly around the call return (0x1802aa8ab): obfuscated state machine (jmp 0x1802aa340);
  immediately does movzwl %ax,%eax; testw %ax,%ax; sets state 0x96/0x27 and jumps to dispatcher.
  The caller's successor code is VM-obfuscated; tracing it further via gdbstub single-step /
  breakpoints is the next lever.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
