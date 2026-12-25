import struct, sys
from capstone import *

DLL = r"C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll"
b = open(DLL, 'rb').read()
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

def r2o(r):
    for name, va, vs, ra, rs in secs:
        if va <= r < va + max(vs, rs): return ra + (r - va)
    return None

md = Cs(CS_ARCH_X86, CS_MODE_64)

def disasm(start, length):
    o = r2o(start)
    for ins in md.disasm(b[o:o+length], start):
        print(f'{ins.address:08x}: {ins.mnemonic:8} {ins.op_str}')

if __name__ == '__main__':
    start = int(sys.argv[1], 16)
    length = int(sys.argv[2], 16) if len(sys.argv) > 2 else 0x400
    disasm(start, length)
