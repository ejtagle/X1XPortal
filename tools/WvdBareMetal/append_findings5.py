#!/usr/bin/env python3
note = """

### Round 71 — fake TEB, GPR capture, CRT startup APIs

* Implemented: GetStartupInfoW (zero + cb=104), GetStdHandle (stdin/out/err
  handles), GetCommandLineA/W (static strings), GetACP 1252, GetOEMCP 437,
  IsValidCodePage, GetCPInfo, InitializeSListHead (zero 16B),
  InterlockedFlushSList, GetEnvironmentStringsW, FreeEnvironmentStringsW,
  GetEnvironmentVariableW, GetModuleHandleW/A/ExW -> 0x180000000,
  GetModuleFileNameW, GetTempPathW/GetCurrentDirectoryW/GetSystemDirectoryW/
  GetWindowsDirectoryW, GetFileAttributesW, IsProcessorFeaturePresent,
  GetCurrentProcess/Thread, GetSystemInfo/GetNativeSystemInfo, GetUserDefaultLCID,
  GetStringTypeW (fills char types), LCMapStringW (copy), MultiByteToWideChar,
  WideCharToMultiByte, CompareStringW, GlobalMemoryStatusEx.
* BUG fixed: Windows x64 args 5+ live at [entry rsp + 40 + 8*(n-5)] — added
  `sarg(args,n)` using args[4] (saved entry rsp). Previously MultiByteToWideChar
  read dst/dstlen from wv_args[4]/[5] (saved rsp!) and corrupted the stack.
* __chkstk reads gs:[0x10] (TEB StackLimit) -> GS base 0 gave #GP at 0x180756bd7.
  Added teb_install(): TEB @0x02000000 (StackBase 0x210000, StackLimit 0x100000,
  Self@0x30, ids, TLS pointer@0x58 -> array 0x02000800 -> block 0x02002000 with
  the .tls template copied from 0x1850f1000, _tls_index 0x1815ce888=0; PEB at
  0x02001000 ImageBase+ProcessHeap; GS_BASE MSR 0xC0000101=0x02000000).
  MUST be called after map_image() (image VM needs mapping for the TLS template).
* ISR stubs now save all 15 GPRs to ex_regs[] (gen_isr.py) and exception_report
  prints REGS + CR2.
* Current crash: after InitializeSListHead -> #GP at 0x1805f136c
  `movzwl 0x58(%rcx),%eax` with rcx=0xf000ff53f000ff53 (from [rsp+0x48]);
  other regs: rbp/r13/r14=0xaaaaaaaaaaaaaaaa, rbx/rsi=0x20aaaa, r10=0x180000000,
  r11=0x1807859bb, r15=0x181570dac. Looks like locale/struct walk with an
  uninitialized/garbage pointer. GetProcAddress lookups LCMapStringEx /
  LocaleNameToLCID return 0 (api-ms-win-core-localization-l1-2-1).
* kernel.bin 35,128 B (69 sectors); boot sector reads 80 sectors CHS loop.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
