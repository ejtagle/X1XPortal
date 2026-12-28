#!/usr/bin/env python3
note = """

## Rounds 66-70 — Bare-metal Bochs harness for widevinecdm (long mode works)

Goal: run `widevinecdm.dll` with no Windows OS around it. The CDM's OS
surface is small (197 imports from 7 DLLs: kernel32 166, advapi32 20,
user32 4, winmm 3, shell32 2, ole32 1, dbghelp 1; no crypt32), so a
freestanding x86-64 kernel under Bochs can host it and the Bochs debugger
can watch the device-key generation.

What was built (`tools/WvdBareMetal/`):

* `bootsector.S` — 512-byte floppy boot sector linked at 0x7c00 (ld.lld +
  boot.ld so `ljmp`/`lgdt` relocations resolve). Real mode → COM1 init →
  INT13h read 16 sectors (2..17, one track) to 0x10000 → lgdt → PE →
  32-bit page tables at 0x300000 (PML4 0x300000/PDPT 0x301000/PD 0x302000,
  512 x 2 MiB identity pages) → PAE/LME/PG → 64-bit → jump kernel.
  GDT has separate 32-bit (0x08) and 64-bit (0x18) code descriptors,
  0x10 flat data.
* `kstart.S` + `kernel.c` — kernel linked at 0x10000 (linker.ld), `cli`,
  COM1 diagnostics (CR0/CR3/CR4, memory dump), then `hlt` loop.
  kernel's `putc` mirrors every char to port 0xE9.
* `build.bat` — clang --target=x86_64-elf + ld.lld; `make_floppy.py` — 1.44MB
  image (boot sector LBA 0, kernel from LBA 1).
* `bochs.ini` — Bochs 3.1 (portable zip extracted to %TEMP%\\bochs),
  floppy boot, COM1 file output, `port_e9_hack: enabled=1, all_rings=1`,
  `log:` file, `debug: action=ignore, unmapped=report, cpu0=report`.

Bugs found & fixed on the way (all real):
1. boot sector was assembled but never linked → ljmp/lgdt fields were 0.
2. `ljmp $seg, $off` is the GAS two-operand far-jump form (single operand is
   rejected).
3. .org must stay 0; linking at 0x7c00 makes labels absolute, so DS=0 and
   GDTR base = `.long gdt` (no +0x7c00).
4. GDT descriptor quads were missing the limit low word (…FFFF); a
   system-descriptor loop in Bochs VGA BIOS came from that.
5. PAE page-table entries are 8 bytes: the PD fill loop must step by 8
   (`(%edi,%ecx,8)`), and zero all three 4KiB tables (3072 dwords).
   With stride 4 the high dword of PDE0 became 0x200083 → garbage PA → #UD.
6. Boot sector left IF=1 after `sti`; kernel has no IDT, so the PIT IRQ0
   fired immediately. `cli` at kstart entry fixes it.

Verified: Bochs 3.1 floppy boot → "S123" + page-table dump via port 0xE9 →
"45" → `K1: kernel_main entered / CR0=0x80000011 CR3=0x300000 CR4=0x20 /
mem@0x10000: c4c748fa … / KDONE`. So freestanding long mode + COM1 works.

Debugging trick: Bochs `port_e9_hack` + `debug: action=ignore, unmapped=report`
logs every 0xE9 write as `8-bit write to 00e9 = XX` (hex) — decode to text
to get stage markers. `debug: action=ignore, cpu0=report` prints the full
fault register dump (RIP/CR0-4/EFER/descriptors) without the PIT spam.

Next: ATA PIO read of widevinecdm.dll from a disk image, PE loader (sections,
relocs, imports), stub the 197 imports (VirtualAlloc/Protect, file I/O,
GetProcAddress/LoadLibrary…), fake TEB/PEB via GS_BASE, then host vtable and
`CreateCdmInstance`/`Initialize`/`CreateSession` (as in x1xwvforge.cpp) →
dump device key when generated.
"""
p = r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md"
with open(p, "a", encoding="utf-8") as f:
    f.write(note)
print("appended")
