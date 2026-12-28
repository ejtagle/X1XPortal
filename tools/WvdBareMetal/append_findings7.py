#!/usr/bin/env python3
note = """

### Round 73 — fake ntdll/kernel32 export images; DllMain TRUE; InitOnce/CreateEvent

* gen_fake_mods.py: synthetic PE32+ images from the real system export name
  tables (kernel32 1698 names / 110592 B, ntdll 2522 names / 167936 B). Each
  export name i -> function RVA of a 32-byte stub:
    B8 <id>            mov eax,id
    49 BB <imm64>      mov r11,target  (kernel patches target=wv_ext_common)
    41 FF E3           jmp r11
  Export dir + AddressOfFunctions/Names/NameOrdinals all synthetic; names sorted.
* make_hd.py: fake_kernel32.bin at LBA 48000, fake_ntdll.bin at LBA 49000.
* kernel load_one_fake(lba, phys, va): read PE image via ATA into 0x1E000000
  (kernel32) / 0x1E800000 (ntdll); wv_map_range(va,phys,size) maps the same
  physical pages at 0x7ff800000000 / 0x7ff900000000 via 4K PTEs (LDR ntdll
  base updated to 0x7ff900000000); patches each stub id to a global id (>=1000),
  movabs target to wv_ext_common (wvextra.S: movl %eax,wv_stub_index; jmp
  wv_stub_common); wv_ext_register(id, name) -> wv_dispatch prints
  "[ext] <name> a0..". wvapi: map_phys_4k + wv_map_range + ext namespace.
* Result: export parsing passed. Next: #BP vec 0x29 at 0x180767d8c --
  __report_gsfailure: calls IsProcessorFeaturePresent(0x17=
  PF_FASTFAIL_AVAILABLE), gets 1 -> "int 0x29". Root cause: InitOnceExecuteOnce
  stub returned 0 without running its callback -> state left broken.
* Implemented InitOnceExecuteOnce: if *(u64*)once!=0 -> 1; else call
  fn(once,param,ctx) via win_call3, set *once=1, return 1.
  IsProcessorFeaturePresent now returns 0 for 0x17; TryAcquireSRWLockExclusive -> 1.
* Then DllMain returned 1 (TRUE, success) -> InitializeCdmModule_4 runs:
  locks, CreateEventW. CreateEventW stub returned 0 -> abort int3 at 0x180589512
  (test rax,rax; je). Implemented CreateEventW/CreateSemaphoreW -> fake handles
  (g_handles_next=0x6000+), CloseHandle/SetEvent/ResetEvent ->1,
  WaitForSingleObject(Ex)->0, ReleaseSemaphore->1.
* Then much further: many SRW locks, VirtualAlloc commits, VirtualFree
  (MEM_DECOMMIT=0x4000) on 0x315000400000 len 0x200000 then re-commit
  (0x315000401000 1 page, 0x315000404000 ~0x1ea000) repeatedly. New #BP at
  0x18069d67c = PartitionAlloc abort: 0x18069d297 call 0x18068a600(rcx=page)
  -> false -> je 0x18069d67b. Validator: rcx&=~0xfff; rax=*rcx;
  rax ^= *(rax+0x3638); return rax==-1. Our fresh page is zero -> falsy.
  VirtualFree is currently a no-op (does not zero/unmap) - needs real decommit
  semantics. Memory now clearly Chromium PartitionAlloc (2MB superpage masks).
* kernel.bin 40016 B (79 sectors); boot reads 80 sectors (still fits).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
