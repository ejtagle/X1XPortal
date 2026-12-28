/* Call a Windows x64 ABI function (RCX, RDX, R8, R9 + 32B shadow space)
   from our System V C code.
   SysV signature:  uint64_t win_call3(uint64_t fn, uint64_t a, uint64_t b, uint64_t c)
                    rdi=fn, rsi=a, rdx=b, rcx=c
   Windows:         rcx=a, rdx=b, r8=c, r9=0 */
    .text
    .globl win_call3
win_call3:
    subq $40, %rsp          /* 32B shadow + 8 pad -> rsp%16 == 0 */
    movq %rcx, %r8          /* c */
    movq %rsi, %rcx         /* a */
    xorl %r9d, %r9d
    movq %rdi, %r11         /* fn */
    callq *%r11
    addq $40, %rsp
    ret
