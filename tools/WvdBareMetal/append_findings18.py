#!/usr/bin/env python3
note = """

### Round 83 — abort = bad_optional_access on an empty global optional (likely FileIO)

* Bochs debugger breakpoint at __report_gsfailure 0x180767d60: hit; return address
  [rsp]=0x1805866cf. rsi at hit = 0x1807a0998 -> that's the string
  "bad_optional_access was thrown in -fno-exceptions mode"
  (the 6 call sites of the failure wrapper are libc++ throw stubs:
  length_error / bad_array_new_length / bad_optional_access / out_of_range /
  bad_cast / bad_function_call).
* Break at bad_optional_access wrapper 0x1801e5e80 -> [rsp]=0x18027e5fb,
  i.e. caller 0x18027e5d0 = std::optional::value():
     cmpb $0,0xc(%rcx); jne ok; ... call ..; testb $1,0xc(%rsi);
     je -> bad_optional_access.
  rsi (optional object) = 0x1815cfda8 (a global in .data) with engaged byte = 0.
* 0x1815cfda8 refs: accessor 0x18027e730 (returns &optional; TLS-ish init via
  gs:0x58/_tls_index path) and constructor 0x18027e790 (sets vtable
  0x18079fef8, flags 0, calls 0x180589470).
* Hypothesis: this is the FileIO/persistent-storage optional — CreateFileIO was
  called and we returned NULL (we never implemented it). Next: implement
  CreateFileIO host object: vtable {Open(name,size), Read(), Write(data,size),
  Close()}, client callbacks vtbl {OnOpenComplete(client,status),
  OnReadComplete(client,status,data,size), OnWriteComplete(client,status)};
  status 0=success/1=inUse/2=error; in-memory file store is fine.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
