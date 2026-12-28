#!/usr/bin/env python3
note = """

### Round 72 — PEB Ldr module list; next blocker = ntdll PE export parsing

* Added stack dump at fault (STACK: 40 qwords from saved RSP) and PEBDUMP.
* Added per-call API trace `<Name>` (in addition to first-time arg logging) and
  API return-address `ret=` logging (from [entry rsp]).
* Return addresses: LCMapStringW ret=0x1807739f5, WideCharToMultiByte
  ret=0x180772c34, InitializeSListHead ret=0x1807578a6 (inside CRT init
  0x180757844). After InitializeSListHead no more API calls -> crash in
  obfuscated 0x1805f0d40 (frame 0x338, locals 0xAAAAAAAA), recursive with
  0x1805f0aa0 / 0x1805f1af0 -> 0x1805f1c90.
* Diagnosed the crashing code as an LDR module list walk:
  movzwl 0x58(%rcx) = BaseDllName.Length, movq 0x60(%rcx) = Buffer
  (LDR_DATA_TABLE_ENTRY layout), and 0xa0(%rsp)=PEB, 0xa8=PEB->Ldr,
  [rsp+0x48] = iterator following InLoadOrderModuleList Flink.
  PEB->Ldr (PEB+0x18) was 0 (PEBDUMP confirmed).
* teb_install now builds PEB_LDR_DATA @0x02003000 (Length 0x58, Initialized 1)
  and 3 LDR_DATA_TABLE_ENTRYs @0x02004000/4100/4200: widevinecdm.dll
  (base 0x180000000), KERNEL32.DLL (0x7ff800000000), ntdll.dll
  (0x7ff800001000); all 3 list heads (InLoadOrder/InMemoryOrder/
  InInitializationOrder), FullDllName@0x48 + BaseDllName@0x58 UNICODE_STRING,
  DllBase@0x30, SizeOfImage@0x40.
* With Ldr present the crash MOVED: now #PF at 0x1805f36cf reading
  CR2=0x7ff80000103c = fake ntdll base+0x3c (e_lfanew) -> code parses PE
  headers / export dir of ntdll (0x1805f2aa0..0x1805f4334, called indirectly):
  e_lfanew -> SizeOfOptionalHeader@+0x14 -> NumberOfRvaAndSizes@+0x84 ->
  export directory. No "ntdll"/"kernel32"/"NtQuery"/"RtlGet" strings in the CDM
  -> export lookup is hash-based (VMP).
* Also fixed GetCPInfo (was writing MaxCharSize bytes wrongly -> 0x3f01 DBCS).
* NEXT: fake kernel32/ntdll images mapped at 0x7ff800000000/0x7ff800001000 with
  real export name tables (generated from system ntdll/kernel32 exports),
  function entries -> generic stubs; then see which hashed APIs get called.
"""
open(r"G:\workspace\X1XPortal\tools\StreamingPortals\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
