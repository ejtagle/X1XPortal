#!/usr/bin/env python3
"""Build a 1.44 MB floppy image: boot sector at LBA 0, kernel.bin from LBA 1."""
import os

base = r"G:\workspace\X1XPortal\tools\WvdBareMetal"
boot = open(os.path.join(base, "bootsector.bin"), "rb").read()
assert len(boot) == 512, f"boot sector is {len(boot)} bytes"
kernel = open(os.path.join(base, "kernel.bin"), "rb").read()
print(f"boot sector {len(boot)} bytes, kernel {len(kernel)} bytes "
      f"({-(-len(kernel) // 512)} sectors)")

img = bytearray(2880 * 512)
img[0:512] = boot
img[512:512 + len(kernel)] = kernel
out = os.path.join(base, "floppy.img")
open(out, "wb").write(img)
print(f"wrote {out} ({len(img)} bytes)")
