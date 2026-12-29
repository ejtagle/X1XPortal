# -*- coding: utf-8 -*-
note = """

### Round 150 — PEB image + synthetic chrome.exe call-chain frame: privacy challenge becomes 4268 B (native size)

* Goal: mimic the native 9.9 verified-host recipe: PEB.ImageBaseAddress/ImagePathName -> chrome.exe,
  chrome.exe in the module list, and a call-chain frame inside chrome.exe.
* teb_install(): PEB Ldr list extended to 4 entries: widevinecdm.dll(base 0x180000000), KERNEL32.DLL,
  ntdll.dll, chrome.exe(base 0x140000000 size 0x4c0000); PEB+0x10 ImageBaseAddress = 0x140000000;
  PEB+0x20 ProcessParameters -> 0x02007000, UNICODE_STRING ImagePathName at +0x60 -> 0x02007800
  (C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe).
* RtlCaptureStackBackTrace ext stub: after the scanned CDM frames append one synthetic frame 0x140001234
  (=> BT n=9) so the chain should see widevinecdm.dll -> chrome.exe.
* GetModuleFileNameW(h=0) now returns C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe.
* First run with PEB=0x7ff600000000 FAULTED: vec=0x0e CR2=0x7ff60000003c -> CDM reads PE header at
  PEB.ImageBaseAddress+0x3c. Fix: mapped the real chrome.exe PE image at its preferred base 0x140000000:
  new helpers in wvapi.c wv_alloc_phys()/wv_map_fixed(); kernel load_chrome_exe() reads chrome.exe
  (hd.img LBA 65536) into tmp 0x1D000000, allocates 0x4c0000 bytes at g_phys_next, maps 4K pages at
  0x140000000, copies headers+sections. Physical free gap 0x1C23D000..0x1E000000 is enough (->0x1C6FD000).
* Result: **challenge 4268 B (exactly the native verified length; after-update msg len 0x10ac)** —
  the VmpData now is 2209+ bytes with certificate (we can parse it from QEMU host memory dump qok2.bin,
  guest CID blob at host 0x14bdc680000+0x155c1):
    f1 cert 1161
    f2 331 x3 signed (file_name STILL EMPTY; hashes+sigs valid)
    f2 17  widevinecdm.dll (name only)   -> index 3
    f2 12  chrome.exe      (name only)   -> index 4
    f6 0,1,2 ; f7 [3,4] ; no f8
  (native verified: signed entries have names, chain [2,0], f8=0)
* License still field10=1 -> OnRejectPromise p3 exc0 sys0x16.
* => PEB/call-chain forgery works (chain now reaches chrome.exe) but the CDM still could not match the
  chain modules to the signed host-file entries: all three host SignedBinaryInfo.file_name are EMPTY.
  The module-name strings for the name-only entries come from the PEB module list; the host file_name
  must come from another source. Until that is fixed the chain stays [3,4] (unsigned name-only entries),
  no current_process_file_index, and the server answers TAMPERED.
* Tried earlier (no effect on file_name): full HostFile paths, GetFinalPathNameByHandleW +\\\\? prefix,
  CharUpperW, QueryDosDeviceW only C:. Next ideas: inspect only the file_name assignment path
  (watchpoint/breakpoint on the empty 0a 00 field), test other string APIs (CompareStringEx/
  LCMapStringEx/GetUserDefaultLocaleName etc. are UNKNOWN via GetProcAddress), or patch the VmpData
  source object / serialized CID before the privacy request.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
