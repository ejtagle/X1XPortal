#!/usr/bin/env python3
note = """

### Round 70d — API semantics + on-demand paging; CDM reaches CRT startup

* wvapi.c now implements: thread/process ids, GetLastError/SetLastError,
  QPC/QPF, GetSystemTimeAsFileTime, critical-section no-ops (return TRUE for
  InitializeCriticalSectionEx/AndSpinCount), Tls*/Fls* slots, LoadLibraryExW/W
  -> fake handle 0x7ff800000000, GetProcAddress -> our import thunks (+
  extra "ProcessPrng" thunk in wvextra.S, index 197 -> PRNG fill),
  Void VirtualProtect (returns 1), GetProcessHeap -> 0x55550000,
  HeapAlloc/Free/ReAlloc/Size (bump heap at 0x12000000 with size header),
  VirtualAlloc/VirtualFree.
* First failures found: ProcessPrng lookup returned 0 -> the CDM ran int3 at
  0x180737233 (abort) after InitializeCdmModule_4; GetProcessHeap returned 0.
  With those fixed, InitializeCdmModule_4 ran much further.
* VirtualAlloc(0x315000000000, 0x800000000, MEM_RESERVE=0x2000, PAGE_NOACCESS)
  then repeated VirtualAlloc(0x3150000001000, 0x1000, MEM_COMMIT=0x1000,
  PAGE_READWRITE=4) -> page fault CR2=0x3150000001000 before we mapped it.
  Added a page-table walker: l4=0x300000, l3/l2/l1 pages from bump pool
  0x1A000000, data pages from 0x1C000000 (all inside the identity-mapped
  low 1GB; the VirtualAlloc VA is mapped 4KiB pages via our new tables).
  heap bump moved 0x12000000, valloc fallback 0x13000000.
* After that: SetLastError, GetStartupInfoW, GetStdHandle, GetCommandLineA,
  GetCommandLineW, GetACP, InitializeSListHead -> #GP (vec 13) at
  0x1805f1530, error code 0 (CR2=0). Those APIs still return 0; likely need
  real STARTUPINFOW/command-line/ACP implementations.
* DllMain still returns 0 (and after it we call InitializeCdmModule_4 manually
  then GetCdmVersion; currently crashes inside CRT init before that returns).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
