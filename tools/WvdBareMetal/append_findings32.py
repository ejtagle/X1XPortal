#!/usr/bin/env python3
note = """

### Round 97 — VerifyCdmHost_0 implemented; service-certificate round works

* kernel_main now builds a HostFile[3] array at 0x1F900000 (24-byte entries
  {wchar_t* path; HANDLE file; HANDLE sig_file}): wide names chrome.exe,
  chrome.dll, widevinecdm.dll (at 0x1F900200), handles 0x7001..0x7006
  (file=0x7001+2i, sig=0x7002+2i) and calls win_call3(0x1801d5050, hf, 3, 0).
* Needed: syscall_init() must be called BEFORE Verify (it was only called before
  CreateCdmInstance). Verify does a syscall (0x1802a7441 syscall) -> #UD when
  EFER.SCE=0. Moved syscall_init() before Verify (removed later duplicate).
* Implemented GetFinalPathNameByHandleW in the ext namespace (wv_streq helper):
  for 0x7001..0x7006 returns the wide path
  "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe" (+ .sig / chrome.dll / etc).
  Without it: 0 -> #UD at 0x18027f678.
* After that VerifyCdmHost_0 returned and OnSessionMessage became
  type=0 len=0x2 : CHALLENGE_HEX:0804 (SERVICE_CERTIFICATE_REQUEST) - verified
  path entered.
* Kernel size: 66048 -> trimmed exception_report blocks (DBTRACE, LOWMEM,
  RIPBYTES then OPTD, PEBDUMP, MEMPAGE@rbx) -> 64944.
* Kernel mailbox now a multi-round loop: for round 0..7: print CHALLENGE_HEX,
  wait mailbox seq != last_seq, UpdateSession(promise=2+round), pump, if
  msg_count unchanged break. mailbox.py rewritten: multi-round (latest
  CHALLENGE_HEX after 'waiting for license mailbox' marker), seq++ per round,
  clears the mailbox sector at start (a STALE mailbox from a previous run was
  consumed: len 0x66e instead of 0x2cc).
* Results:
  - Verify + forced optionals (1,0): round0 0804 -> 716 service cert ->
    UpdateSession -> OnRejectPromise exc=2 sys=0x86 (rejected).
  - Verify + forced optionals (0,0): round0 0804 -> 716 -> ACCEPTED (new msg
    count=2) -> round1 challenge 1722 -> license 1645 -> UpdateSession promise=3
    -> ReportMetrics 0,6,7,8,9 -> OnRejectPromise exc=0 sys=0x16 (22) again.
    NOTE: native after the service cert produced a 4268 B challenge with
    encrypted_client_id; we got 1722 B (plain) again.
* Current code: optionals forced 0,0 (wvapi.c longjmp else branch), Verify on.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
