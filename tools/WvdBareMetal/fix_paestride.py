#!/usr/bin/env python3
p = r"G:\workspace\X1XPortal\tools\WvdBareMetal\bootsector.S"
s = open(p, "r", encoding="utf-8").read()

old_zero = ("    # zero the 4 KiB PML4 at 0x300000 (1024 dwords)\n"
            "    mov $0x300000, %edi\n"
            "    xor %eax, %eax\n"
            "    mov $1024, %ecx\n"
            "    rep stosl")
new_zero = ("    # zero 12 KiB: PML4(0x300000)+PDPT(0x301000)+PD(0x302000)\n"
            "    mov $0x300000, %edi\n"
            "    xor %eax, %eax\n"
            "    mov $3072, %ecx\n"
            "    rep stosl")
assert old_zero in s
s = s.replace(old_zero, new_zero, 1)

old_store = "    mov %eax, (%edi,%ecx,4)\n"
new_store = "    mov %eax, (%edi,%ecx,8)     # 8-byte PAE entries\n"
assert old_store in s
s = s.replace(old_store, new_store, 1)

open(p, "w", encoding="utf-8").write(s)
print("patched OK")
