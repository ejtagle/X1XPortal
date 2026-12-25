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
imagebase = struct.unpack_from('<Q', b, opt + 24)[0]
for i in range(n):
    o = sec + i * 40
    name = b[o:o+8].rstrip(b'\0').decode('latin1')
    vs, va, rs, ra = struct.unpack_from('<IIII', b, o + 8)
    secs.append((name, va, vs, ra, rs))

def r2o(r):
    for name, va, vs, ra, rs in secs:
        if va <= r < va + max(vs, rs):
            return ra + (r - va)
    return None

md = Cs(CS_ARCH_X86, CS_MODE_64)
md.detail = True

def dis(rva, nbytes=200):
    o = r2o(rva)
    code = b[o:o+nbytes]
    out = []
    for ins in md.disasm(code, rva):
        out.append((ins.address, ins.mnemonic, ins.op_str, ins))
    return out

def show(rva, n=40):
    print(f'--- {rva:#x} ---')
    for i, (addr, mn, ops, ins) in enumerate(dis(rva)[:n]):
        print(f'{addr:08x}: {mn:8} {ops}')
        if mn == 'ret' or mn == 'int3':
            break

if __name__ == '__main__':
    start = 0x1D5050
    ins = dis(start, 80)
    for addr, mn, ops, i in ins[:20]:
        print(f'{addr:08x}: {mn:8} {ops}')
    print()
    for addr, mn, ops, i in ins[:20]:
        if mn == 'call':
            try:
                t = int(ops, 16)
                print('call target', hex(t))
                show(t, 60)
            except ValueError:
                pass
        if mn in ('ret', 'int3'):
            break
