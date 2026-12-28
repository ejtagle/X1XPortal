/* SYSCALL entry: Windows-style raw syscall (rax=nr, r10/rdx/r8/r9 = args).
   We log the number, return 0 and iretq back to the instruction after syscall. */
    .text
    .globl syscall_entry
syscall_entry:
    movq %rsp, sys_saved_rsp(%rip)
    movq %rcx, sys_saved_rcx(%rip)      /* return RIP */
    movq %r11, sys_saved_r11(%rip)      /* saved RFLAGS */
    movq %rdi, sys_saved_rdi(%rip)
    movq %rsi, sys_saved_rsi(%rip)
    movl %eax, %edi                     /* nr */
    movq %r10, %rsi                     /* a1 */
    /* rdx = a2 already */
    movq %r8, %rcx                      /* a3 */
    movq %r9, %r8                       /* a4 */
    andq $-16, %rsp
    callq syscall_dispatch
    movq sys_saved_rsp(%rip), %rsp
    movq sys_saved_rdi(%rip), %rdi
    movq sys_saved_rsi(%rip), %rsi
    movq sys_saved_rcx(%rip), %rcx
    movq sys_saved_r11(%rip), %r11
    pushq $0x10                         /* SS */
    pushq sys_saved_rsp(%rip)           /* RSP */
    pushq %r11                          /* RFLAGS */
    pushq $0x18                         /* CS */
    pushq %rcx                          /* RIP */
    iretq

    .bss
    .align 8
sys_saved_rsp: .quad 0
sys_saved_rcx: .quad 0
sys_saved_r11: .quad 0
sys_saved_rdi: .quad 0
sys_saved_rsi: .quad 0
