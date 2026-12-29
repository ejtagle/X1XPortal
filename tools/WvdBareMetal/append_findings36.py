#!/usr/bin/env python3
note = """

### Round 101 — timeline of the verified run (positions in E9 log)

* calling VerifyCdmHost_0 @23848 -> QueryDosDeviceW x80 @26113..30760 (inside the
  Verify call!) -> calling InitializeCdmModule_4 @32649 -> CreateThread @33030
  -> "worker stopped" @37460 -> RtlCaptureStackBackTrace @41097 ->
  CreateThread again @57578 -> "worker stopped" @57709 ->
  OnSessionMessage 0804 @74390, 1722 @102619.
  So the path/device-name work (GetFinalPathNameByHandleW, QueryDosDeviceW) is
  synchronous inside VerifyCdmHost_0; RtlCaptureStackBackTrace happens after
  the first worker was abandoned (during CreateCdmInstance/Initialize?), and
  a SECOND CreateThread occurs later (its worker also abandoned at 57709).
  (CreateThread word appears 5x in log including [api] lines.)
* Hypothesis: the abandoned worker threads (longjmp) likely also did some
  setup the CDM later expects (e.g. vmp_data build / privacy state).
* Still: after service cert accepted -> plain 1722 LicenseRequest -> reject 22.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
