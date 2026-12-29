/* SYSCALL entry: Windows-style raw syscall (rax=nr, r10/rdx/r8/r9 = args).
   We log the number, return 0 and iretq back to the instruction after syscall.
   NOTE: Windows ABI nonvolatile XMM6..15 are saved (SysV C would clobber). */
    .text
    .globl syscall_entry
syscall_entry:
    movq %rsp, sys_saved_rsp(%rip)
    movq %rcx, sys_saved_rcx(%rip)      /* return RIP */
    movq %r11, sys_saved_r11(%rip)      /* saved RFLAGS */
    movq %rdi, sys_saved_rdi(%rip)
    movq %rsi, sys_saved_rsi(%rip)
    movq %rdx, sys_saved_rdx(%rip)
    movq %r8, sys_saved_r8(%rip)
    movq %r9, sys_saved_r9(%rip)
    movq %r10, sys_saved_r10(%rip)
    subq $160, %rsp
    movdqu %xmm6, 0(%rsp)
    movdqu %xmm7, 16(%rsp)
    movdqu %xmm8, 32(%rsp)
    movdqu %xmm9, 48(%rsp)
    movdqu %xmm10, 64(%rsp)
    movdqu %xmm11, 80(%rsp)
    movdqu %xmm12, 96(%rsp)
    movdqu %xmm13, 112(%rsp)
    movdqu %xmm14, 128(%rsp)
    movdqu %xmm15, 144(%rsp)
    movl %eax, %edi                     /* nr */
    movq %r10, %rsi                     /* a1 */
    /* rdx = a2 already */
    movq %r8, %rcx                      /* a3 */
    movq %r9, %r8                       /* a4 */
    andq $-16, %rsp
    callq syscall_dispatch
    movq sys_saved_rsp(%rip), %rsp
    subq $160, %rsp
    movdqu 0(%rsp), %xmm6
    movdqu 16(%rsp), %xmm7
    movdqu 32(%rsp), %xmm8
    movdqu 48(%rsp), %xmm9
    movdqu 64(%rsp), %xmm10
    movdqu 80(%rsp), %xmm11
    movdqu 96(%rsp), %xmm12
    movdqu 112(%rsp), %xmm13
    movdqu 128(%rsp), %xmm14
    movdqu 144(%rsp), %xmm15
    addq $160, %rsp
    movq sys_saved_rdi(%rip), %rdi
    movq sys_saved_rsi(%rip), %rsi
    movq sys_saved_rdx(%rip), %rdx
    movq sys_saved_r8(%rip), %r8
    movq sys_saved_r9(%rip), %r9
    movq sys_saved_r10(%rip), %r10
    movq sys_saved_rcx(%rip), %rcx
    movq sys_saved_r11(%rip), %r11
    cmpb $0, sys_trace_on(%rip)
    je 2f
    orq $0x100, %r11                    /* TF: single-step after this syscall */
2:
    pushq $0x10                         /* SS */
    pushq sys_saved_rsp(%rip)           /* RSP */
    pushq %r11                          /* RFLAGS */
    pushq $0x18                         /* CS */
    pushq %rcx                          /* RIP */
    iretq

    .bss
    .align 8
    .globl sys_saved_rsp
sys_saved_rsp: .quad 0
    .globl sys_saved_rcx
sys_saved_rcx: .quad 0
sys_saved_r11: .quad 0
sys_saved_rdi: .quad 0
sys_saved_rsi: .quad 0
sys_saved_rdx: .quad 0
sys_saved_r8: .quad 0
sys_saved_r9: .quad 0
sys_saved_r10: .quad 0
