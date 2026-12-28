#!/usr/bin/env python3
p = r"G:\workspace\X1XPortal\tools\WvdBareMetal\bootsector.S"
s = open(p, "r", encoding="utf-8").read()

# remove the page-table dump call sequence (up to mov %cr4)
i = s.find("    movl 0x300000, %ebx")
j = s.find("    mov %cr4, %eax", i)
assert i > 0 and j > i
s = s[:i] + s[j:]

# remove the print_hex helper (from its comment to gdt align)
i2 = s.find("print_hex:")
# back up to the comment line start
k = s.rfind("\n", 0, i2)
if "# print EBX" in s[k - 60:i2]:
    i2 = s.rfind("\n# print EBX", 0, i2) + 1
i3 = s.find("    .align 8\ngdt:", i2)
assert i2 > 0 and i3 > i2
s = s[:i2] + s[i3:]

# add counters before .org 510
a = "    .org 510\n"
assert a in s
s = s.replace(a, "read_left: .byte 0\nread_count: .byte 0\n\n" + a, 1)

open(p, "w", encoding="utf-8").write(s)
print("cleaned")
