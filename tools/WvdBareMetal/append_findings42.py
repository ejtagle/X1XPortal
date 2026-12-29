# -*- coding: utf-8 -*-
note = """

### Round 109 — guest-memory scan: plaintext ClientIdentification found (237-byte VmpData in read-fail state)

* Added `wv_scan_needle` (wvapi.c, called from kernel.c after CHALLENGE_HEX) + hex_dump of the hit page(s).
* In the old (ReadFile default-fail) flow the privacy challenge is 2284 B and a plaintext
  serialized ClientIdentification is in guest RAM at 0x315000058523 (395 B):
  5 NameValue client_info + caps f6 (12 B) + f7 = 237-byte VmpData (3 x `12 44 0a 00 1a 40 <SHA512(empty)>`
  entries; names empty; then `12 11 0a 0f widevinecdm.dll 30 00 30 01 30 02 38 03`).
* Also found the SHA512(empty) hashes at 0x3150000444100.. (3x64 B) = a host-hash vector.
* NOTE: the log shows CDM actually calls ReadFile(0x7001,buf,0x2710)/GetFileSizeEx(0x7002) on the HostFile
  handles; wvapi had no handlers -> default 0 -> it hashed empty files. That's why VmpData was garbage.

### Round 110 — real HostFile contents + timing: CDM's per-chunk work is the bottleneck

* make_hd.py: hd.img CYL 130->800 (412,876,800 B). Host files appended from LBA 65536:
  chrome.exe 65536 (4819096), chrome.exe.sig 74949 (1427), chrome.dll 74952 (319271064),
  chrome.dll.sig 698529 (1427), widevinecdm.dll.sig 743396 (1427). widevinecdm.dll itself = LBA 2048.
* wvapi ReadFile/GetFileSizeEx handlers for handles 0x7001..0x7006 read ATA sectors via exported
  ata_read_sector (kernel.c no longer static). First bug: lpNumberOfBytesRead is args[3] (r9), not sarg(4).
* With real reads the CDM hashes 4.8 MB + 319 MB + 23 MB: 34,750 ReadFile calls.
  Bochs timing (rdtsc): our handler ~1.3% of the per-chunk time; CDM work (hashing) = 99%.
  Bochs rate ~1.7 ReadFile/s -> 5h+ for chrome.dll. Not feasible.
* Tried ips=0 -> Bochs refuses to start (reverted to 100000000).

### Round 111 — QEMU instead of Bochs: ~15-30x faster, same flow

* Downloaded QEMU 11.2 Windows installer (qemu.weilnetz.de/w64/2026/qemu-w64-setup-20261218.exe),
  extracted with 7-Zip to %TEMP%\\qemu (qemu-system-x86_64.exe).
* Command (see below): -accel tcg -m 512 -cpu max -boot a -drive floppy + hd -chardev file,id=dbg,path=e9_qemu.bin
  -device isa-debugcon,iobase=0xe9,chardev=dbg -serial file:COM1_qemu.log -display none -monitor none -no-reboot
* mailbox.py: if env WV_E9FILE is set, e9text() reads that raw debugcon file (no Bochs log parsing).
* Results: fast-fail flow reached KDONE in <20 s (vs 5.5 min Bochs), byte-identical outcome
  (0804 -> 716 -> 2284 -> 1645 -> OnRejectPromise p3 exc0 sys0x16). Full hashing ~12 min at ~60 ReadFile/s.

### Round 112 — corrected wvcdm handle mapping: privacy challenge 4252 B (encrypted_client_id 3680)

* First full-hash run: wvcdm handle 0x7005 pointed at LBA 698532 but make_hd did not copy the DLL there
  (it is at 2048). Fixed hf_lba[4]=2048. Challenge went 2284 -> 4252 B; field 8 len 4000,
  encrypted_client_id 3680, iv 16, encrypted_privacy_key 256.
* License still 1645 B, field 10 = 1 (PLATFORM_TAMPERED) -> OnRejectPromise p3 exc0 sys0x16.

### Round 113 — QEMU host memory dump: our VmpData = native(2213) - 16 bytes, file names empty

* ReadProcessMemory on qemu-system-x86_64.exe: scan for SHA512(exe/dll/wvcdm) -> 3 copies of the entries.
  Guest heap at host base ~0x239646b3100 etc. Our entry (331 B): 0a 00 10 00 1a 40 <hash> 20 01 2a 80 02 <sig>
  (native 341 B has 0a 0a "chrome.exe" ...). dll entry 331, wvcdm entry 331. Then `12 11 0a 0f widevinecdm.dll`,
  then f6 0,1,2, f7=3, (no f8). Native verified: 3 entries with names, f7=[2,0], f8=0.
* 4252 vs native 4268 = 16 B. Difference exactly = names missing from 3 entries (41 B) minus extra
  name-only wvcdm entry (19 B) -> -16. So the CDM produced the right hashes/signatures but the signed
  entries' file_name is EMPTY, and the extra name-only entry breaks the chain index.
* The native verified hash+sig values match ours (entry signature bytes presumably equal).
* Tried (all rebuilt, re-run 12 min, challenge stayed 4252, field10=1):
  1) HostFile.file_path wide strings changed to the three real FULL paths (native vmpnative.cpp uses them);
  2) GetFinalPathNameByHandleW returns the real full paths + \\\\?\\ prefix (Chrome returns that);
  3) CharUpperW handler (single-char + in-place) — it was unhandled before (210 calls a0e.g.0x77);
  4) QueryDosDeviceW: only "C:" returns \\Device\\HarddiskVolume2 (before: any input -> success, 78 calls).
  None changed the 4252 challenge -> file_name is not simply derived from these path APIs.
* Open: where does the CDM get the per-host-file file_name (empty for all 3 in our env but native has them)?
  Candidates: another WinAPI stub returning wrong (CompareStringEx/LCMapStringEx/locale unknown via GetProcAddress),
  or the name is built from the call-chain/module lookup (RtlCaptureStackBackTrace frames) which in our env is
  fake; native verified needs chrome.exe frame in the chain.

### Round 114 — how to run (QEMU, ready to reuse)

  cd tools\\WvdBareMetal
  cmd /c build.bat ; python make_floppy.py        (make_hd.py only if hd.img missing)
  %TEMP%\\qemu\\qemu-system-x86_64.exe -accel tcg -m 512 -cpu max -boot a \\
    -drive file=floppy.img,format=raw,if=floppy -drive file=hd.img,format=raw,if=ide,index=0 \\
    -chardev file,id=dbg,path=e9_qemu.bin -device isa-debugcon,iobase=0xe9,chardev=dbg \\
    -serial file:COM1_qemu.log -display none -monitor none -no-reboot
  set WV_E9FILE=G:\\workspace\\X1XPortal\\tools\\WvdBareMetal\\e9_qemu.bin ; python mailbox.py
  (files: challenge_r0/r1.bin, license_r0/r1.bin; e9_qemu.bin is raw text)
* Kernel currently: fast-fail line REMOVED; real ReadFile handlers active; hf_lba[4]=2048;
  getfinalpath returns \\\\?\\ paths; CharUpperW handled; QDD only C:.
* RFSTAT lines in E9 every 64 reads show handler-inner vs total rdtsc.
* To stop: kill qemu-system-x86_64 and the python mailbox; QEMU leaves KDONE halted process running.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
