#!/usr/bin/env python3
note = """

### Round 76 — CDM host interface + CreateCdmInstance reached; raw syscall handled

* Reviewed native/x1xwvforge.cpp: host vtable Host_11 (19 slots), Buffer vtable
  (5: Destroy,Capacity,Data,SetSize,Size), cdm vtable indices: 0 Initialize(3
  bools), 3 CreateSession(promise, sessionType, initDataType, initData, len),
  5 UpdateSession(promise, sessionId, sidLen, resp, respLen), 8 TimerExpired,
  17 QueryOutputProtectionStatus(status,linkType,hdcp), 18 SetStorageId.
* wincall.S: added win_call4 (rcx/rdx/r8/r9) and win_call6 (2 stack args).
* gen_hoststubs.py -> wvhoststubs.S: thunks ids 10000..10018 = host vtable,
  10050 = GetCdmHost, 10100..10104 = Buffer vtable, 10200..10203 = FileIO.
  wvapi.c: dispatch these ranges BEFORE ext (idx>=1000); ext limited to <10000.
* wvhost.c: host_init/host_set_cdm/host_dispatch. Arena 0x1F000000 (no clash:
  only 21 pages committed so far -> g_phys_next ~0x1C015000). Implements
  Allocate->Buffer {vtbl,data,cap,size}, SetTimer (list), GetCurrentWallTime
  (double via xmm0!), OnInitialized, OnResolveNewSessionPromise (capture sid),
  OnResolvePromise, OnRejectPromise, OnSessionMessage (capture message bytes),
  OnSessionKeysChange log, CreateFileIO->0 (TODO), RequestStorageId log.
* kernel.c after GetCdmVersion: host_init(); syscall_init();
  CreateCdmInstance = win_call6(0x1d4d90, 11, "com.widevine.alpha", 16,
  wv_gethost_thunk, 0, 0) -> host_set_cdm(cdm) -> win_call4(vt[0], cdm, 1,1,0)
  Initialize(allowDistinctive=1, allowPersistent=1, hwSecure=0).
* Bug: #GP at kernel 0x181c0 movaps from wv_buf_thunks (8 mod 16). Fixed with
  .align 16 in generated tables + aligned(16) on C vtable arrays.
* Then CreateCdmInstance ran!! [host] GetCdmHost version=0xb -> host object.
  CDM did VirtualAlloc, QPC, LoadLibraryExW dxva2.dll, GetProcAddress(
  OPMGetVideoOutputsFromHMONITOR)->0 (unknown), more VirtualAlloc... then
  #UD at 0x180216805 = `syscall` (EFER.SCE was 0).
* Implemented syscall: bootsector GDT gains 0x20 data descriptor (for SYSCALL
  SS=CS+8); syscall.S entry saves rsp/rcx/r11/rdi/rsi; SysV
  syscall_dispatch(nr, r10, rdx, r8, r9); rebuild iretq frame
  (SS=0x10,RSP,RFLAGS=r11,CS=0x18,RIP=rcx); syscall_init(): EFER|=SCE,
  STAR=0x18<<32, LSTAR=syscall_entry, SFMASK=0.
  Boot read 96->128 sectors (kernel 49808 B = 98 sectors).
* Got: [syscall] nr=0xb7 a1=0xfffffffffffffffe a2=0x20f8d0
  a3=0xaaaaaaaaaaaaaaaa a4=0xaaaaaaaaaaaaaaaa ; returned 0.
  Then #UD with frame RIP=0x0b, CS=0x18, RFLAGS=0x10002, RSP=0x20f858
  (rax=0x180216c1a = `popq %rsi; retq` epilogue reached via jump table).
  Likely wrong syscall result / something after syscall. Registers at fault:
  rbx=0x421af2f897bf5d11 rcx=0x20 rdx=0x501a rsi=0x70 rdi=0xab956bbd
  rbp=0x87e6eb95 r8=0x409d910bb33e22b3 r9=0x20fde8 r10=-2 r11=0x27
  r12=0x409d910bb33e22b3 r13=0xf594ae7c r14=0x20f8d0 r15=0x1807a3dd0.
* NEXT: figure out syscall 0xb7 (probably a Windows NT syscall) semantics and
  expected result; or whether stack/iretq handling is subtly wrong.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
