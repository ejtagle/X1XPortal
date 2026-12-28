# 64-bit kernel entry. Placed first in .text so it lands at the very start
# of kernel.bin (which is loaded/linked at 0x10000). The boot sector jumps
# here in long mode.
    .section .text.start, "ax"
    .globl _start
_start:
    cli                         # no IDT yet: keep maskable interrupts off
    # RSP was set by the boot sector; re-anchor it to a known-good spot.
    movq $0x210000, %rsp
    movq %cr4, %rax
    orq $0x600, %rax            # OSFXSR | OSXMMEXCPT -> enable SSE
    movq %rax, %cr4
    call kernel_main
.Lhang:
    hlt
    jmp .Lhang
