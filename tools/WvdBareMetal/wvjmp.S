/* tiny setjmp/longjmp used to abort a worker-thread run once the optional
   object is engaged (worker otherwise continues into a trap). */
    .text
    .globl wv_setjmp
wv_setjmp:
    /* rdi = jmpbuf (8 qwords): rbx,rbp,r12,r13,r14,r15,rsp,rip */
    movq %rbx, 0(%rdi)
    movq %rbp, 8(%rdi)
    movq %r12, 16(%rdi)
    movq %r13, 24(%rdi)
    movq %r14, 32(%rdi)
    movq %r15, 40(%rdi)
    leaq 8(%rsp), %rax
    movq %rax, 48(%rdi)
    movq (%rsp), %rax
    movq %rax, 56(%rdi)
    xorl %eax, %eax
    ret

    .globl wv_longjmp
wv_longjmp:
    /* rdi = jmpbuf, rsi = value */
    movq 0(%rdi), %rbx
    movq 8(%rdi), %rbp
    movq 16(%rdi), %r12
    movq 24(%rdi), %r13
    movq 32(%rdi), %r14
    movq 40(%rdi), %r15
    movq 48(%rdi), %rsp
    movq %rsi, %rax
    jmp *56(%rdi)
