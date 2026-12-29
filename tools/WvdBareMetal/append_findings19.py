#!/usr/bin/env python3
note = """

### Round 84 — FileIO host object implemented; still bad_optional_access later

* Implemented CreateFileIO host object in wvhost.c (struct Fio {vtbl,client,
  name_ptr,name_len,opened}, in-memory file store g_files[16]):
   - fio_dispatch(0) Open(name,len): if opened -> OnOpenComplete(client,1);
     else record name, opened=1 -> OnOpenComplete(client,0)
   - fio_dispatch(1) Read: find stored data -> OnReadComplete(client,0,data,size)
     (nullptr/0 if not found)
   - fio_dispatch(2) Write(data,size): store -> OnWriteComplete(client,0)
   - fio_dispatch(3) Close: opened=0
   callbacks via win_call3(cv[0],client,status,0) / win_call4(cv[1],client,0,dp,ds)
   / win_call3(cv[2],client,0,0) where cv=*(client).
* Flow now: CreateFileIO -> obj at 0x1f000000; [fio] Open "common" len=6;
  [fio] Read "common" -> 0 bytes. Then more syscalls (0x12a class 1e at
  rip=0x1803d3e82; class 7 at rip=0x180219d71), locks, WaitForSingleObject
  0x6004, then the SAME abort path (IsProcessorFeaturePresent 0x17 ...
  ExitProcess(3) -> int3 0x180763298, #BP rflags=2).
* OPT instrumentation (syscall log): byte at 0x1815cfda8+0xc (engaged flag) is
  0 at every syscall; bytes +0x40/+0x41 are 1 (object initialized).
* value() caller from stack: [0x20d028]=0x18039febd, inside another state machine
  0x18039f2d0: call accessor 0x18027e730 -> call value() 0x18027e5d0 -> test eax.
  (0x1802192db / 0x18021a4de also call accessor->value() and branch on eax).
* Still not all FileIO satisfied => the optional 0x1815cfda8 stays empty; need to
  find what should engage it.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
