#!/usr/bin/env python3
"""Insert a hex-print helper + page-table entry dump into bootsector.S."""
p = r"G:\workspace\X1XPortal\tools\WvdBareMetal\bootsector.S"
s = open(p, "r", encoding="utf-8").read()

anchor = "    mov %cr4, %eax\n    or $0x20, %eax              # PAE\n"
dump = (
    "    movl 0x300000, %ebx\n"
    "    call print_hex\n"
    "    movl 0x301000, %ebx\n"
    "    call print_hex\n"
    "    movl 0x302000, %ebx\n"
    "    call print_hex\n"
    "    movl 0x302004, %ebx\n"
    "    call print_hex\n"
)
assert anchor in s
s = s.replace(anchor, dump + anchor, 1)

helper = (
    "\n# print EBX as 8 hex digits to port 0xE9; clobbers eax, ecx, edx\n"
    "print_hex:\n"
    "    mov $8, %ecx\n"
    "2:  rol $4, %ebx\n"
    "    mov %bl, %al\n"
    "    and $0xF, %al\n"
    "    cmp $10, %al\n"
    "    jb 3f\n"
    "    add $87, %al\n"
    "    jmp 4f\n"
    "3:  add $48, %al\n"
    "4:  mov $0xe9, %dx\n"
    "    outb %al, %dx\n"
    "    dec %ecx\n"
    "    jnz 2b\n"
    "    ret\n"
)
anchor2 = "    .align 8\ngdt:\n"
assert anchor2 in s
s = s.replace(anchor2, helper + "\n" + anchor2, 1)

open(p, "w", encoding="utf-8").write(s)
print("inserted")
