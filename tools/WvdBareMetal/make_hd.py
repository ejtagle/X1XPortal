#!/usr/bin/env python3
"""Build the ATA disk image holding widevinecdm.dll at LBA 2048 (1 MiB)
   plus the synthetic kernel32/ntdll export images (gen_fake_mods.py).

   Round 109: the image is enlarged (CYL=800) and the three real Chrome host
   files + their .sig files are appended from LBA 65536 on, so the CDM's
   ReadFile/GetFileSizeEx on the HostFile handles can hash the real bytes.
"""
import os

CYL, HEADS, SPT = 800, 16, 63
TOTAL = CYL * HEADS * SPT * 512           # 412,876,800 bytes
LBA = 2048
K32_LBA = 48000
NTDLL_LBA = 49000
base = r"G:\workspace\X1XPortal\tools\WvdBareMetal"
app = r"C:\Program Files\Google\Chrome\Application"
ver = app + r"\159.0.8154.113"
wvdir = ver + r"\WidevineCdm\_platform_specific\win_x64"
dll = wvdir + r"\widevinecdm.dll"

img = bytearray(TOTAL)
data = open(dll, "rb").read()
print("dll", len(data), "sectors", (len(data) + 511) // 512)
img[LBA * 512:LBA * 512 + len(data)] = data

for name, lba in (("fake_kernel32.bin", K32_LBA), ("fake_ntdll.bin", NTDLL_LBA)):
    b = open(os.path.join(base, name), "rb").read()
    off = lba * 512
    img[off:off + len(b)] = b
    print(name, len(b), "at LBA", lba, "sectors", (len(b) + 511) // 512)

# host files (round 109): exe, exe.sig, dll, dll.sig, widevinecdm.dll (already at LBA 2048), wvcdm.sig
HOST = [
    ("chrome.exe", app + r"\chrome.exe", 65536),
    ("chrome.exe.sig", ver + r"\chrome.exe.sig", 74949),
    ("chrome.dll", ver + r"\chrome.dll", 74952),
    ("chrome.dll.sig", ver + r"\chrome.dll.sig", 698529),
    ("widevinecdm.dll.sig", wvdir + r"\widevinecdm.dll.sig", 743396),
]
for name, path, lba in HOST:
    b = open(path, "rb").read()
    off = lba * 512
    assert off + len(b) <= TOTAL, (name, len(b), lba)
    img[off:off + len(b)] = b
    print(name, len(b), "at LBA", lba, "sectors", (len(b) + 511) // 512)

out = os.path.join(base, "hd.img")
open(out, "wb").write(img)
print("wrote", out, len(img), "cyl", CYL, "heads", HEADS, "spt", SPT)
