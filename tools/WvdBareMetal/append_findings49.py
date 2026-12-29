# -*- coding: utf-8 -*-
note = """

### Round 156 — TLB-flush fix makes the read-trap work; CDM still never reads HostFile.file_path

* Bug found: after unmap_4k (clearing the PTE) there was no invlpg, so the CPU kept using the stale
  TLB entry and the dummy read did NOT fault. Added `asm volatile("invlpg (%0)" :: "r"(va))` in
  unmap_4k (wvapi.c). Kernel 64992 B.
* Re-run: e9 now shows exactly ONE "!!! EXCEPTION vec=0e" with CR2=0x300000000 and one PF-RECOVER —
  that is our own dummy read self-test (intentional). The CDM still never touches the page.
* Full flow reproduced: reads 34750, OnSessionMessage 2 (0804 + 4268), OnRejectPromise 1, KDONE.
  license field10 = 1; scanhit_tlb.bin -> VmpData identical (3 signed entries with EMPTY file_name,
  name-only widevinecdm.dll + chrome.exe, f6 [0,1,2], f7 [3,4], no f8).
* Confirmed conclusion: SignedBinaryInfo.file_name does NOT come from HostFile.file_path nor from the
  NT-format GetFinalPathNameByHandleW result. Remaining candidates for the names (native standalone
  vmpnative.exe gets them even though chrome modules are not loaded): the .sig file contents, the
  binary's own PE metadata/version resource, or a module-list path lookup.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
