# -*- coding: utf-8 -*-
note = """

### Round 153 — QueryDosDeviceW return length off-by-one fix; still field10=1

* QueryDosDeviceW was returning o+1 (chars written INCLUDING the nul). Windows returns the
  number of characters written NOT including the terminating null. Fixed to return o.
  (GetFinalPathNameByHandleW already returns n excluding null.)
* Rebuilt (65008 B) + full QEMU run with early mailbox: challenge 4268, field10=1,
  OnRejectPromise p3 exc0 sys0x16. scanhit_qdd.bin -> VmpData identical (2209, empty names,
  chain [3,4], no f8). So the QDD length was not it either.
* Native VmpData survey (all vmpdata_*.bin in %TEMP%): EVERY native blob (including standalone
  vmpnative with chain [2,3,4,5] and no f8) has the 3 host SignedBinaryInfo entries NAMED
  chrome.exe/chrome.dll/widevinecdm.dll. Name-only extra entries appear for other modules
  (vmpnative.exe/kernel32/ntdll or empty). So host names are normally produced from host-file
  metadata independent of whether chrome modules are loaded.
* Current state: PEB image + module list + chain frame + NT GetFinalPathName + full hashes all in
  place; only host entry file_name is empty -> chain entries are the name-only [3,4] instead of
  matching [2,0], no f8, field10=1.
* Suspects still open: (a) our QEMU Z4 watchpoint may not catch READS (should test Z3/Z2 on a known
  read to validate the round-151 conclusion that HostFile.file_path is never read); (b) the
  GetFinalPathNameByHandleW caller @0x1802aa8ab state machine (obfuscated) may use the path for
  validation only; (c) some API stub returns wrong data (string/locale/syscall).
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
