#!/usr/bin/env python3
note = """

### Round 80 — TF single-step trace: the ret target is 0 (bad state-machine exit)

* Implemented Trap Flag single-stepping: gen_isr.py isr_common now checks vector
  ==1 (#DB) -> db_handler (C) -> restores all GPRs from ex_regs -> iretq.
  syscall.S (after 0x12a) ORs 0x100 (TF) into the iret RFLAGS if sys_trace_on.
  Trace stored in memory at 0x1FC00000 (rip,rsp pairs, 250000 max), not serial
  (serial-per-step was too slow: 1771 lines in 150s).
  exception_report dumps last 400 pairs: "DT <rip> <rsp>".
* RESULT: 2852 steps traced (0xB24). Tail:
  ... dispatch 0x1802272a0 -> 0x1802280ca (cmpq $0,[rsp+0x148], cmov
  eax=9/0x10c)  [rsp=0x20f870] -> ... -> dispatch -> 0x180229666
  -> 0x18022966c .. 0x180229671 (pop rbp; pop rsi; retq; rsp 0x20f870->0x20f878
  ->0x20f880) -> RIP=0x0 (ret popped 0 from [0x20f880]) -> executes 0,2,4
  (low-memory zeros) -> RIP=6 fadd [rcx=0xaa654914] -> #PF.
* So it is NOT a mystery jump: the function returns to 0 because the state
  machine took a bad exit block (0x180229666 has no stack unwind!).
  At 0x1802280d3: [rsp+0x148] = 0x95934df99090623a != 0 -> eax=0x10c branch
  (if zero -> eax=9). The chosen state led to the bare epilogue with rsp still
  at the frame base 0x20f870.
* [rsp+0x148] is a hash/accumulator: init from r11 @0x180227107; copied from
  0x178(%rsp) @0x180228b7c; shifted-read @0x180228f6f (movq 0x148, shr cl);
  xorq rax @0x18022a5e7 (rax = (0xD39BC19A+[rsp+0x64]) * [rcx+r8*8]);
  cmp @0x1802280d3. Looks like an opaque/integrity hash check value.
* kernel.bin 56304 B (110 sectors); boot reads 128.
* Note: TF tracing left enabled from the 0x12a syscall onward (2852 steps).
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
