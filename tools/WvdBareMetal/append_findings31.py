#!/usr/bin/env python3
note = """

### Round 96 — KEY INSIGHT: our flow = "without VerifyCdmHost_0" path -> licence field10=0

* From tools/VmpNative/VMP_FINDINGS.md (native harness experience):
  - WITHOUT VerifyCdmHost_0: first challenge = plain LicenseRequest (tears 1722 B)
    with plaintext client_id, no vmp_data field; licence 1645 B field 10 = 0.
  - AFTER Verify: first message = SignedMessage type=4 (SERVICE_CERTIFICATE_REQUEST,
    literally 08 04, 2 B) -> POST -> 716 B service certificate (SignedMessage
    type 5) -> then a LicenseRequest SignedMessage with encrypted_client_id
    (4268 B, field 8) -> accepted licence field 10 = 5, keys via
    OnSessionKeysChange.
  => Our bare-metal flow got the 1722 B plain LicenseRequest (matches the
     no-Verify path) and its licence (field 10 absent=0) gets REJECTED by the
     CDM (system code 22 / 0x86 etc). Native verified licence (field10=5) was
     accepted (3 keys etc).
* So the likely fix: call VerifyCdmHost_0 (export 0x1d5050) with an array of 3
  HostFile { wchar_t* file_path; HANDLE file; HANDLE sig_file; } =
  {chrome.exe + .sig, chrome.dll + .sig, widevinecdm.dll + .sig} and count 3
  (reference x1xwvforge.cpp lines 52-58, 546-556).
  The VMP notes say VerifyCdmHost_0 returns true "as soon as possible" and
  processes files asynchronously: later it calls GetFinalPathNameByHandleW/
  QueryDosDeviceW on the host file handles (IAT hooks) — we currently have no
  real file handles / GetFinalPathNameByHandleW etc in the fake WinAPI.
* Next: implement VerifyCdmHost_0 + HostFile handles in the bare-metal harness
  so the CDM enters the service-certificate flow (expect 2-byte "08 04" msg).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
