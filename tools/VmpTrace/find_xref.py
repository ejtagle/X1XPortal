import struct
from capstone import *

DLL = r"C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll"
b = open(DLL, 'rb').read()

# parse sections
pe = struct.unpack_from('<I', b, 0x3c)[0]
n = struct.unpack_from('<H', b, pe + 6)[0]
opt = pe + 24
optSize = struct.unpack_from('<H', b, pe + 20)[0]
sec = pe + 24 + optSize
secs = []
for i in range(n):
    o = sec + i * 40
    name = b[o:o+8].rstrip(b'\0').decode('latin1')
    vs, va, rs, ra = struct.unpack_from('<IIII', b, o + 8)
    secs.append((name, va, vs, ra, rs))
    print(name, hex(va), hex(vs), hex(ra), hex(rs))

def r2o(r):
    for name, va, vs, ra, rs in secs:
        if va <= r < va + max(vs, rs): return ra + (r - va)
    return None

slot_abs = 0x7FFEFD1BDAD8
base = 0x7FFEFBC10000
slot_rva = slot_abs - base
print('slot rva', hex(slot_rva))

md = Cs(CS_ARCH_X86, CS_MODE_64)
hits = []
text = next(s for s in secs if s[0] == '.text')
name, va, vs, ra, rs = text
i = ra
while i < ra + rs - 6:
    if b[i] == 0xFF and b[i+1] in (0x15, 0x25):
        disp = struct.unpack_from('<i', b, i + 2)[0]
        ins_rva = va + (i - ra)
        tgt = ins_rva + 6 + disp
        if tgt == slot_rva:
            hits.append(ins_rva)
            print('HIT call site rva', hex(ins_rva))
    i += 1
print('hits', len(hits))
for h in hits[:10]:
    o = r2o(h) - 24
    print('--- disasm around', hex(h), '---')
    for ins in md.disasm(b[o:o+120], h - 24):
        print(f'{ins.address:08x}: {ins.mnemonic:8} {ins.op_str}')
