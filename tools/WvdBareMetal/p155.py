# -*- coding: utf-8 -*-
# ---- wvapi.c: helper exports ----
p='wvapi.c'; s=open(p,encoding='utf-8').read()
s += """

/* round 155: read-trap for the HostFile path page (#PF recovery) */
static uint64_t g_pf_va, g_pf_pa;
void wv_set_trap_page(uint64_t va, uint64_t pa) { g_pf_va = va; g_pf_pa = pa; }
void wv_unmap_4k_export(uint64_t va) { unmap_4k(va); }
void wv_map_4k_export(uint64_t va, uint64_t pa) { map_phys_4k(va, pa); }
int wv_fix_pf(uint64_t cr2) {
    if (g_pf_va && cr2 >= g_pf_va && cr2 < g_pf_va + 0x1000) { map_phys_4k(g_pf_va, g_pf_pa); return 1; }
    return 0;
}
"""
open(p,'w',encoding='utf-8',newline='').write(s)

# ---- kernel.c: exception_report returns int + #PF recover ----
p='kernel.c'; s=open(p,encoding='utf-8').read()
s=s.replace('void exception_report(uint64_t vec, uint64_t *sp) {','int exception_report(uint64_t vec, uint64_t *sp) {',1)
old="""    kputc('\\n');
    for (;;) __asm__ volatile("hlt");
}

static void idt_install(void) {"""
new="""    kputc('\\n');
    if (vec == 14) {
        extern int wv_fix_pf(uint64_t cr2);
        if (wv_fix_pf(cr2)) { kputs("PF-RECOVER\\n"); return 1; }
    }
    for (;;) __asm__ volatile("hlt");
    return 0;
}

static void idt_install(void) {"""
assert old in s
s=s.replace(old,new,1)
# ---- kernel.c: put HostFile path strings on a 4K-mapped page and unmap it before Verify ----
old2="""        uint8_t *hp = (uint8_t *)0x1F900000ULL;      /* HostFile[3] */
        uint16_t *sp = (uint16_t *)0x1F900200ULL;    /* wide strings */"""
new2="""        uint8_t *hp = (uint8_t *)0x1F900000ULL;      /* HostFile[3] */
        uint64_t path_va = 0x300000000ULL;           /* round 155: separate 4K mapping for strings */
        {
            extern uint64_t wv_alloc_phys(uint64_t pages);
            extern void wv_map_4k_export(uint64_t va, uint64_t pa);
            extern void wv_set_trap_page(uint64_t va, uint64_t pa);
            extern void wv_unmap_4k_export(uint64_t va);
            uint64_t ppa = wv_alloc_phys(1);
            wv_map_4k_export(path_va, ppa);
            zero_range(path_va, 0x1000);
            wv_set_trap_page(path_va, ppa);
        }
        uint16_t *sp = (uint16_t *)0x300000000ULL;   /* wide strings (4K page) */"""
assert old2 in s
s=s.replace(old2,new2,1)
old3="""        uint64_t vr = win_call3(0x1801d5050ULL, (uint64_t)hp, 3, 0);"""
new3="""        { extern void wv_unmap_4k_export(uint64_t va); wv_unmap_4k_export(path_va); }
        uint64_t vr = win_call3(0x1801d5050ULL, (uint64_t)hp, 3, 0);"""
assert old3 in s
s=s.replace(old3,new3,1)
open(p,'w',encoding='utf-8',newline='').write(s)

# ---- isrstubs.S: recoverable #PF path after exception_report returns 1 ----
p='isrstubs.S'; s=open(p,encoding='utf-8').read()
old="""    movq %rsp, %rsi          # frame
    andq $-16, %rsp
    call exception_report
1:  hlt
    jmp 1b
db_path:"""
new="""    movq %rsp, db_frame(%rip)
    movq %rsp, %rsi          # frame
    andq $-16, %rsp
    call exception_report
    testq %rax, %rax
    jz 1f
    movq db_frame(%rip), %rsp
    addq $16, %rsp           # drop vector + error code
    movq ex_regs+0(%rip), %rax
    movq ex_regs+8(%rip), %rbx
    movq ex_regs+16(%rip), %rcx
    movq ex_regs+24(%rip), %rdx
    movq ex_regs+32(%rip), %rsi
    movq ex_regs+40(%rip), %rdi
    movq ex_regs+48(%rip), %rbp
    movq ex_regs+56(%rip), %r8
    movq ex_regs+64(%rip), %r9
    movq ex_regs+72(%rip), %r10
    movq ex_regs+80(%rip), %r11
    movq ex_regs+88(%rip), %r12
    movq ex_regs+96(%rip), %r13
    movq ex_regs+104(%rip), %r14
    movq ex_regs+112(%rip), %r15
    iretq
1:  hlt
    jmp 1b
db_path:"""
assert old in s
s=s.replace(old,new,1)
open(p,'w',encoding='utf-8',newline='').write(s)
print('patched')
