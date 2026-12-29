#!/usr/bin/env python3
note = """

### Round 100 — service cert response is valid (type 5, serial 1705b917...) but next request still plain

* Decoded license_r0.bin (716 B): SignedMessage f1=5 (SERVICE_CERTIFICATE),
  f2=711 B DrmCertificate (serial 1705b917...) = the same service cert the
  native traces saw. It gets accepted (new OnSessionMessage follows).
* Nevertheless the following LicenseRequest is 1722 B plain (no encrypted
  client id), not the 4268 B privacy request. So after service-cert acceptance
  the CDM still does not use privacy/encrypted client id in our environment.
* No further unhandled API calls after the QueryDosDeviceW/RtlCaptureStackBackTrace
  work (ReadFile/GetFileSizeEx never called - our file handles never read).
* Ideas for next: maybe the CDM needs the actual 'VerifyCdmHost' vmp_data to be
  built from file hashes/signatures (needs ReadFile on host files) and a call
  chain including chrome.exe; or a dedicated service-cert API instead of
  UpdateSession. VMP_FINDINGS says a 'tampered' verified host still produced a
  4316 B encrypted challenge (field10=1), i.e. privacy request happens whenever
  Verify was called...
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
