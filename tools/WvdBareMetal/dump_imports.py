#!/usr/bin/env python3
"""Dump widevinecdm.dll imports (dll, name) in IAT order; emit JSON for codegen."""
import struct, json

dll_path = r"C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll"
d = open(dll_path, "rb").read()
pe = struct.unpack_from("<I", d, 0x3C)[0]
opt = pe + 24
nsec = struct.unpack_from("<H", d, pe + 6)[0]
optsz = struct.unpack_from("<H", d, pe + 20)[0]
sec = opt + optsz
secs = []
for i in range(nsec):
    o = sec + 40 * i
    vsz, va, rawsz, raw = struct.unpack_from("<IIII", d, o + 8)
    secs.append((va, vsz, raw, rawsz))

def r2o(rva):
    for va, vsz, raw, rawsz in secs:
        if va <= rva < va + vsz:
            return raw + (rva - va)
    return None

imp = r2o(0x15AD1FC)
out = []
i = 0
while True:
    oft, ts, fc, nr, ft = struct.unpack_from("<IIIII", d, imp + 20 * i)
    if nr == 0:
        break
    dll = d[r2o(nr):].split(b"\0")[0].decode()
    t = r2o(oft or ft)
    j = 0
    while True:
        v = struct.unpack_from("<Q", d, t + 8 * j)[0]
        if v == 0:
            break
        name = d[r2o(v & 0x7FFFFFFF) + 2:].split(b"\0")[0].decode()
        out.append((dll, name, ft + 8 * j))
        j += 1
    i += 1

names = [x[1] for x in out]
print("total", len(out), "unique", len(set(names)))
from collections import Counter
dups = {k: v for k, v in Counter(names).items() if v > 1}
print("dups:", dups)
json.dump(out, open(r"G:\workspace\X1XPortal\tools\WvdBareMetal\imports.json", "w"), indent=0)
print("first 10:", names[:10])
