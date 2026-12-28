#!/usr/bin/env python3
"""Enumerate the import table of a PE (x64) DLL: DLLs + function names + ordinals."""
import struct, sys

path = sys.argv[1] if len(sys.argv) > 1 else r"C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll"
data = open(path, "rb").read()
print(f"{path} ({len(data)} bytes)")

pe_off = struct.unpack_from("<I", data, 0x3c)[0]
assert data[pe_off:pe_off+4] == b"PE\0\0", "not a PE"
coff = pe_off + 4
num_sections = struct.unpack_from("<H", data, coff + 2)[0]
opt_size = struct.unpack_from("<H", data, coff + 16)[0]
opt = coff + 20
magic = struct.unpack_from("<H", data, opt)[0]
print(f"PE magic: 0x{magic:04x} ({'PE32+' if magic == 0x20b else 'PE32'})")
dd_off = opt + (112 if magic == 0x20b else 96)
def rva_to_off(rva):
    sec_off = opt + opt_size
    for i in range(num_sections):
        base = sec_off + i * 40
        vsz, va, raw_sz, raw_ptr = struct.unpack_from("<IIII", data, base + 8)
        if va <= rva < va + max(vsz, raw_sz):
            return raw_ptr + (rva - va)
    return None

imp_rva, imp_size = struct.unpack_from("<II", data, dd_off + 1 * 8)
print(f"import directory: RVA 0x{imp_rva:x} size {imp_size}")
imp_off = rva_to_off(imp_rva)
total = 0
i = 0
while True:
    desc = imp_off + i * 20
    if desc + 20 > len(data): break
    oft, tds, fwd, name_rva, ft = struct.unpack_from("<IIIII", data, desc)
    if name_rva == 0: break
    name = data[rva_to_off(name_rva):].split(b"\0")[0].decode()
    thunk_off = rva_to_off(oft or ft)
    funcs = []
    j = 0
    while True:
        val = struct.unpack_from("<Q", data, thunk_off + j * 8)[0]
        if val == 0: break
        if val & (1 << 63):
            funcs.append(f"#{val & 0xffff}")
        else:
            hn = rva_to_off(val)
            funcs.append(data[hn + 2:].split(b"\0")[0].decode())
        j += 1
    print(f"\n[{name}] {len(funcs)} imports:")
    for f in funcs:
        print(f"    {f}")
    total += len(funcs)
    i += 1
print(f"\nTOTAL imports: {total}")

# Also list exports
exp_rva, exp_size = struct.unpack_from("<II", data, dd_off + 0 * 8)
if exp_rva:
    eo = rva_to_off(exp_rva)
    nfuncs, nname, addr_funcs, addr_names, addr_ord = struct.unpack_from("<IIIII", data, eo + 20)
    print(f"\nEXPORTS ({nfuncs}):")
    for k in range(nname):
        no = rva_to_off(addr_names) + k * 4
        name = data[rva_to_off(struct.unpack_from("<I", data, no)[0]):].split(b"\0")[0].decode()
        print(f"    {name}")
