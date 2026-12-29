#!/usr/bin/env python3
note = """

### Round 87 — worker trap analysis; own-TEB/TLS experiment; VA/VF cycle

* Trap function 0x18069d240 (heap/segment-ish validation):
    r14 = rcx & 0xffe00000; rsi = [r14+0x1000]; rax=((rcx>>9)&0xfe0);
    rbx = r14+0x1000+rax - ((byte[r14+rax+0x101e]&0x3f)<<5);
    if (!0x18068a600(rbx)) -> je trap 0x18069d67b.
  0x18068a600: rcx&=~0xfff; rax=*(rcx); rax^=*(rax+0x3638); return rax==-1.
  At trap: rcx=0x315000601000, rbx=0x315000601020, r14=0x315000600000, rsi=*(rcx).
  Callers: 0x18069b549, 0x18069b700, 0x18069d786 (+jmp d693/d6a3) — around
  SSE memcpy-ish/allocator code.
* VA/VF cycle: 2MB region 0x315000600000 is VirtualFree(0x200000, MEM_DECOMMIT)
  then re-committed: VirtualAlloc(0x315000601000, 0x1000, MEM_COMMIT) +
  VirtualAlloc(0x315000604000, 0x1ea000 / 0x1da000, MEM_COMMIT) — repeats
  several times (3 cycles seen), trap after the last.
  (our map_4k on commit allocates zeroed fresh page; decommit unmaps)
* Own-TEB/TLS experiment: in CreateThread handler build teb2 = alloc_data_page()
  (copy 0x1000 from 0x2000000), arr2 = new TLS array page, blk2 = copy of
  current TLS block ([*(0x2000058)]), teb2+0x58=arr2, teb2+0x30=teb2,
  wrmsr GS_BASE(0xC0000101)=teb2, call win_call3(start,param,0,0), restore.
  (teb2=0x1c015000, blk2=0x1c017000). Result: SAME trap 0x18069d67c
  (RSP 0x20f310) => not TLS sharing.
* Rust: added wv_rdmsr/wv_wrmsr helpers; g_run_thread_with_teb default 0.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
