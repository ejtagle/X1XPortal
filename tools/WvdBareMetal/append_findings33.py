#!/usr/bin/env python3
note = """

### Round 98 — Verify + all optional combos: still no encrypted-client-id (4268 B) request

* With VerifyCdmHost_0 active (HostFile[3]+GetFinalPathNameByHandleW):
   opt1=1 (with opt2=0 or 1)  -> service-cert UpdateSession REJECTED exc=2 sys=0x86
   opt1=0, opt2=1 -> service cert ACCEPTED -> next challenge 1722 -> license ->
                     OnRejectPromise exc=2 sys=0x86
   opt1=0, opt2=0 -> service cert ACCEPTED -> next challenge 1722 -> license ->
                     OnRejectPromise exc=0 sys=0x16 (22)
  => with Verify, opt1=0 is required for the service certificate to be accepted;
     but the following challenge is still the plain 1722 B LicenseRequest
     (plaintext client_id), never the 4268 B one with encrypted_client_id.
* VMP_FINDINGS: the 4268 B privacy request carries encrypted_client_id (field 8)
  and (in verified-host case) vmp_data in ClientIdentification: VmpData with
  certificates (1161 B), signed_binary_info for chrome.exe/chrome.dll/
  widevinecdm.dll (SHA-512 binary hashes + signatures + flags), host_file_indexes,
  call_chain_file_indexes, current_process_file_index. Verified host technique
  needs chrome.exe in the call chain (trampolines).  Our bare-metal env can't
  produce that easily; maybe the CDM only encrypts the client id when the
  verification/completion state is set (after Verify the VMP data is built
  asynchronously from host files).
* Code state: optionals forced (1,1) at the moment -> with Verify this makes
  the service cert get rejected. Best combo so far is (0,0) (service cert
  accepted, then reject 22).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
