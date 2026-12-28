#!/usr/bin/env python3
"""Build the ATA disk image holding widevinecdm.dll at LBA 2048 (1 MiB)."""
import os

CYL, HEADS, SPT = 130, 16, 63
TOTAL = CYL * HEADS * SPT * 512           # 67,092,480 bytes
LBA = 2048
base = r"G:\workspace\X1XPortal\tools\WvdBareMetal"
dll = r"C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll"
data = open(dll, "rb").read()
print("dll", len(data), "sectors", (len(data) + 511) // 512)
img = bytearray(TOTAL)
img[LBA * 512:LBA * 512 + len(data)] = data
out = os.path.join(base, "hd.img")
open(out, "wb").write(img)
print("wrote", out, len(img), "cyl", CYL, "heads", HEADS, "spt", SPT)
