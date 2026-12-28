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

/* uint64_t win_call4(fn, a, b, c, d): SysV rdi=fn,rsi=a,rdx=b,rcx=c,r8=d
   Windows: rcx=a, rdx=b, r8=c, r9=d */
    .globl win_call4
win_call4:
    subq $40, %rsp
    movq %r8, %r9
    movq %rcx, %r8
    movq %rsi, %rcx
    movq %rdi, %r11
    callq *%r11
    addq $40, %rsp
    ret

/* uint64_t win_call6(fn, a, b, c, d, e, f):
   SysV: rdi=fn, rsi=a, rdx=b, rcx=c, r8=d, r9=e, [rsp+8]=f
   Windows: rcx=a, rdx=b, r8=c, r9=d, [rsp+40]=e, [rsp+48]=f */
    .globl win_call6
win_call6:
    subq $72, %rsp
    movq 80(%rsp), %rax       /* f (was at entry rsp+8) */
    movq %rax, 40(%rsp)       /* 6th Windows arg */
    movq %r9, 32(%rsp)        /* 5th Windows arg = e */
    movq %r8, %r9             /* d */
    movq %rcx, %r8            /* c */
    movq %rsi, %rcx           /* a */
    movq %rdi, %r11
    callq *%r11
    addq $72, %rsp
    ret
