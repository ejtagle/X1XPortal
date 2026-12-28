#!/usr/bin/env python3
note = """

### Round 78 — CreateSession started; syscall 0x12a (ProcessDebugPort)

* Embedded the tears PSSH (68 bytes) and called CreateSession via
  win_call6(vt[3], cdm, promise=1, sessionType=0, initDataType=0 (Cenc), pssh, 68).
  Then host_pump loop + dump CHALLENGE_HEX from captured OnSessionMessage.
* CreateSession ran: VirtualAlloc, then syscall nr=0x12a:
  a1=0xffffffffffffffff (NtCurrentProcess), a2=7 (ProcessDebugPort),
  a3=0x20fe00 buf, a4=8 (len), a5(stack)=0 (ReturnLength NULL).
  => NtQueryInformationProcess(ProcessDebugPort). We zero the 8-byte buffer
  (debug port 0) and return 0.
* Still crash after: #PF err=0 RIP=0x6 (!!) CR2=0xaa654914, RSP=0x20f888.
  REGS: rax=0x180229666 rcx=0xaa654914 rbx=0xaaaaaaaa rdi=0x20fee0
  r11=0x315000080040 rdx=0x533f r8=0x1a.
  (identical before/after the DebugPort answer)
* Also: full GP reg preservation in syscall.S (rdx,r8,r9,r10 + earlier
  rdi,rsi,rcx,r11) — Windows restores all regs except rax on syscall return;
  our C handler clobbered them. No change.
* Diagnostics: a5 = [saved_rsp+0x50]; syscall return RIPs logged:
  0xb7 rip=0x180216807 rsp=0x20f828; 0x147 rip=0x180284929 rsp=0x20fcd8;
  0x12a rip=0x18022a8d6 rsp=0x20f840.
  After 0x12a: movl %eax,0x12c(%rsp) (0x18022a8e6), later copied
  0x12c->0x134 at 0x180229247. Function bounds 0x180226e30..0x18022d27b.
* No challenge yet; CreateSession has not returned.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
