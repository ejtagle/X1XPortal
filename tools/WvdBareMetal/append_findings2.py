#!/usr/bin/env python3
note = """

### Round 70b — widevinecdm.dll loaded into the bare-metal kernel

* `tools/WvdBareMetal/make_hd.py` builds `hd.img` (67 MB, CHS 130/16/63) with
  widevinecdm.dll at LBA 2048. Bochs gets `ata0` + `ata0-master: type=disk`;
  guest RAM raised to 512 MB.
* kernel.c: `map_image()` adds PDPT[6] -> PD at 0x303000 and points 48 x 2MiB
  pages at physical 0x04000000, so the DLL appears at its preferred
  ImageBase 0x180000000 (no relocations needed). Then zero 0x50fa000 bytes
  (SizeOfImage) and ATA-PIO read 44864 sectors from LBA 2048.
* Live E9 output: "dll read done, MZ check: 0x4d 0x5a",
  "e_lfanew=0x78 sig=0x4550", "PE magic=0x020b imagebase=0x180000000
  sizeimage=0x050fa000".
* DLL facts: PE32+ x64, ImageBase 0x180000000, SizeOfImage 0x50fa000,
  entry 0x757b60, 11 sections (.text.. .reloc), export RVA 0x15ad18c
  (CreateCdmInstance), import RVA 0x15ad1fc (197 named imports, 0 ordinals),
  TLS directory RVA 0x15a8350 with 1 callback at 0x1807552b0.
"""
p = r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md"
with open(p, "a", encoding="utf-8") as f:
    f.write(note)
print("appended findings")
