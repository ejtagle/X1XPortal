#!/usr/bin/env python3
"""Mirror each stage-marker outb (to COM1 0x3f8) to port 0xE9 for Bochs logging."""
import re

p = r"G:\workspace\X1XPortal\tools\WvdBareMetal\bootsector.S"
s = open(p, "r", encoding="utf-8").read()

# Find blocks: mov $'X', %al / outb %al,%dx / [comment]  and add an E9 write.
pattern = re.compile(r"(    mov \$'(.)', %al\n    outb %al, %dx[^\n]*\n)")
def repl(m):
    block = m.group(1)
    if "0xe9" in block:
        return block
    return block + "    mov $0xe9, %dx\n    outb %al, %dx\n"

new, n = pattern.subn(repl, s)
open(p, "w", encoding="utf-8").write(new)
print(f"patched {n} stage markers")
