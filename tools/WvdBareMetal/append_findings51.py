# -*- coding: utf-8 -*-
note = """

### Round 158 — deeper VM trace: NT path accepted, state machine runs through string helpers

* Stepped from the GetFinalPathNameByHandleW return (0x1802aa8ab) ~134 instructions.
* Our returned length rax=0x4a (74) is stored at [rsp+0x58] and cmovel sets state 0x96 -> dispatcher
  0x1802aa340: cmp eax,0xa0; mov ecx,[0x1807ae994]; add ecx,eax; cmp ecx,0x9f; ja loop;
  movslq (%r15,%rcx,4),%rax; add r15,rax; jmp *rax  (r15 = jump table base).
* State chain observed: 0x96 -> 0x90 (via 0x1802aafe2/0x1802ab006) -> 0x4b -> helper call into
  0x180755ef0 -> 0x180592450 -> ... -> 0x180606990 -> 0x180696b70.
* At 0x180696b70 (a string/vector helper, GetHandleVerifier+0xaf7a region): reads global at
  0x1850d5940 into rsi; cmpq $1,%rdi; movl 0x5c(%rsi),%r14d; adcq %rdi,%r14; ... then a bit-twiddle
  (bsrq/xor/rol) computing an index and bounds (cmpq $0x101,%r14 / cmpw $0x6e,%di). rsi becomes
  0x1850d5980. This looks like the code that walks the host-file string table.
* Registers at that point: rcx=0x98, rdx=0/0x38/0x7f, rdi=0x20fcc0 -> 0x9, rsi=0x1850d5980.
* Next: keep stepping past 0x180696c43 into the table walk (0x180696db1+) to see where the wide
  name strings are copied into the SignedBinaryInfo entries, and which source buffer holds them.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
