#!/usr/bin/env python3
note = """

### Round 99 — QueryDosDeviceW + RtlCaptureStackBackTrace implemented; still no 4268 B request

* After Verify (opt1=0,opt2=0) the CDM called QueryDosDeviceW 80x (we returned 0)
  -> implemented: returns wide "\\Device\\HarddiskVolume2" for the drive.
  Now 79 successes; flow UNCHANGED (challenge 1722 -> license -> reject 22).
* Also called: [ext] RtlCaptureStackBackTrace(skip=0, capture=0x2710, buf=0x1fbdc0)
  2x. Implemented by scanning the stack (from saved entry rsp) for values in
  0x180000000..0x181000000 (CDM image) and returning them as frames.
  - without a cap: CDM then SPINS on TryAcquire/ReleaseSRWLockExclusive forever
    (log 295k, no OnSessionMessage, no exception) => bogus frames broke it.
  - cap=8: back to the normal flow (challenge 1722 -> license -> ReportMetrics
    0,6,7,8,9 -> OnRejectPromise exc=0 sys=0x16) — no improvement.
* Kernel size juggling: 65552 (129 sectors -> boot fails) -> removed the two
  debug prints -> 65424 fits.
* So the VMP attestation (encrypted_client_id / 4268 B challenge) still not
  produced. Remaining suspects: the actual vmp_data build needs the signed
  binary hashes/signatures of host files (we have fake paths but the file
  handles are fake -> no ReadFile/GetFileSizeEx calls happened), and a valid
  call chain including chrome.exe (our frames are widevinecdm + kernel only).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
