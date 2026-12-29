#!/usr/bin/env python3
note = """

### Round 91 — optional#2 is a boolean; deferred timer also aborts (420 s)

* optional#2 is only read at 0x1803f797b (inside a VM state machine):
    call 0x18027e730 -> call 0x18027e600 -> test eax,eax; setne cl;
    lea eax,[rcx+rcx*2]; add eax,0x1b -> state
  i.e. value is used only as a boolean (std::optional<bool>-ish, flag +0x14).
  0x180510ae0 / 0x180510db0 have NO IAT references (pure VM code).
* Experiment: disabled timer pump (g_timer_pump_enabled = 0 default, added flag)
  and waited 420 s after mailbox (mailbox.py wait 180 -> 420). Result: after
  SetTimer ctx=1 the CDM keeps doing API calls (VirtualAlloc etc) for a while,
  then the SAME bad_optional_access abort (ExitProcess(3) -> #BP 0x180763299,
  rsi=0x1807a0998). No OnSessionKeysChange/OnResolvePromise.
  => pump or no pump both end at optional#2 empty. Not a timing issue.
* This run's challenge was 0x6b9 (1721 B, one byte smaller - protobuf varint),
  proxy 200 -> license.
* kernel 64976 B.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
