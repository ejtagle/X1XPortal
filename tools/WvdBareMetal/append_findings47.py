# -*- coding: utf-8 -*-
note = """

### Round 154 — QEMU Z3 read-watchpoint sanity test FAILS: do NOT trust "CDM never reads HostFile.file_path"

* Test: QEMU -S -gdb, set BOTH Z3,0x02001010,8 (PEB.ImageBaseAddress — definitely read by the CDM:
  forge it to a bad address and it faults at base+0x3c) AND Z3,0x1f900200,0x220 (HostFile paths).
  Continue: e9 grew to >1 MB (VM booted, VerifyCdmHost ran, hashing started). In 40 s: ZERO hits.
* => QEMU's gdbstub watchpoints appear to trigger on WRITES only (the 236 hits in round 151 were all
  our kernel's string writes; Z4 behaved as a write-watch). READ watchpoints (Z3) do not fire here.
* Therefore the round-151 conclusion "CDM never reads HostFile.file_path strings" is INVALID.
  The HostFile path is still a candidate for SignedBinaryInfo.file_name (native vmpnative passes
  the same full paths and gets names for the 3 host entries).
* Robust alternative for a read test: clear the Present bit in the PTE for the HostFile path page
  after filling it (0x1F900000: PTE via the kernel's identity page tables; or just
  unmap_4k(0x1F900000..) for the page), then let the CDM run; any read gives #PF with RIP in CDM
  (exception_report prints vec/rip) — then re-map & continue (needs a recoverable #PF handler).
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
