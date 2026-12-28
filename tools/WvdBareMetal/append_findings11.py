#!/usr/bin/env python3
note = """

### Round 77 — syscalls decoded; CreateCdmInstance + Initialize SUCCESS

* Tried returning 0xC0000005 for syscall 0xb7 -> identical crash.
* Added XMM6-15 save/restore to syscall.S (Windows nonvolatile; SysV C clobbers).
* KEY: zeroing the 0xaa-filled out-buffer at a2 (0x20f8d0, 0x100 bytes) for
  syscall 0xb7 made the CDM continue -> a second syscall appeared.
* syscall nr 0x147 args a1=0x23 a2=0x20fd9e a3=2 a4=0x20fd98 = perfect match for
  NtQuerySystemInformation(SystemKernelDebuggerInformation=0x23, buf, 2, retlen).
  We fill buf[0]=0 (KernelDebuggerEnabled), buf[1]=1 (KernelDebuggerNotPresent),
  *retlen=2. (0xb7 presumably another query; zeroed buffer was enough.)
* RESULT: CreateCdmInstance returned 0x3150000064048!
  Then [host] QueryOutputProtectionStatus -> we called cdm vtbl[17](cdm,0,2,1);
  [host] OnInitialized 0x01 (success!); Initialize returned 0;
  host init state=1; host msg len=0; KDONE (clean halt).
  Also saw GetProcAddress: GdiEntry13 -> UNKNOWN(0).
* CDM object vtable obtained at 0x3150000064048. Next: CreateSession (vtbl[3])
  with the tears PSSH, capture OnSessionMessage -> challenge -> license via
  proxy -> UpdateSession (vtbl[5]) -> keys.
  CreateSession(this, promise, sessionType, initDataType=0(Cenc), pssh, psshLen)
  => win_call6(vt[3], cdm, promise, 0, 0, psshPtr, psshLen).
  tears PSSH base64:
  AAAARHBzc2gAAAAA7e+LqXnWSs6jyCfc1R0h7QAAACQIARIBNRoNd2lkZXZpbmVfdGVzdCIKMjAxNV90ZWFyc3oCU0Q=
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
