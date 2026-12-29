# -*- coding: utf-8 -*-
note = """

### Round 155 — PTE read-trap test: still no sign the CDM reads HostFile.file_path

* Implemented a true read-trap: HostFile wide strings moved to a dedicated 4K page VA 0x300000000
  (wv_alloc_phys(1)+wv_map_4k_export, zero_range, write strings), then wv_set_trap_page + unmap_4k
  before VerifyCdmHost_0. exception_report changed to int; for vec 14 it calls wv_fix_pf(cr2)
  (re-maps that exact page if CR2 is in it) and returns 1 -> isr_common (isrstubs.S) now checks RAX,
  restores rsp=db_frame, addq $16 (vector+errcode), restores all GPRs from ex_regs, iretq.
  (This makes #PF on that page recoverable and logs the full exception report.)
* Removed the QDDin debug print to fit 128 sectors (kernel 64976 B).
* Full QEMU run (early mailbox): reads 34750 completed, OnSessionMessage 2 (0804 + 4268), OnRejectPromise 1,
  KDONE. e9 contains ZERO "!!! EXCEPTION" / "PF-RECOVER".
  -> the CDM never touched the HostFile.file_path page during Verify, hashing, or the privacy
     challenge generation. (Caveat: did not add a dummy-read self-test that unmap actually faults;
     unmap_4k on this explicitly-mapped VA should work.)
* License field10 still 1 -> p3 exc0 sys0x16.
* So both path sources (HostFile.file_path, GetFinalPathNameByHandleW result in NT form) seemingly
  do not yield the SignedBinaryInfo.file_name. Where else could the 3 names come from? Remaining
  candidates: data from the .sig files' parsed cert (we saw no literal name), the file contents'
  own PE metadata/version resource, or the module list (PEB) paths (only loaded modules would have
  names — in native standalone vmpnative.exe the chrome host files were named anyway...).
  Also possible: our PTE-trap test failed to actually unmap (needs dummy-read check next).
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
