#!/usr/bin/env python3
import struct, sys

path = r"C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll"
data = open(path, 'rb').read()
pe = struct.unpack_from('<I', data, 0x3c)[0]
nsec = struct.unpack_from('<H', data, pe + 6)[0]
optsize = struct.unpack_from('<H', data, pe + 20)[0]
opt = pe + 24
magic = struct.unpack_from('<H', data, opt)[0]
imagebase = struct.unpack_from('<Q', data, opt + 24)[0]
sizeimage = struct.unpack_from('<I', data, opt + 56)[0]
print(f"magic={magic:#x} imagebase={imagebase:#x} sizeimage={sizeimage:#x} nsec={nsec}")
secs = []
for i in range(nsec):
    o = opt + optsize + i * 40
    name = data[o:o+8].split(b'\0')[0].decode('latin1')
    vsize, vaddr, rsize, raddr = struct.unpack_from('<IIII', data, o + 8)
    secs.append((name, vaddr, vsize, raddr, rsize))
    print(f"  {name:10} vaddr={vaddr:#010x} vsize={vsize:#x} raww={rsize:#x} rawoff={raddr:#x}")

def rva2off(rva):
    for name, vaddr, vsize, raddr, rsize in secs:
        if vaddr <= rva < vaddr + max(vsize, rsize):
            return raddr + (rva - vaddr), name
    return None, None

rva = 0x15AD910
off, name = rva2off(rva)
print(f"rva {rva:#x} -> off {off:#x} in {name}")
q = struct.unpack_from('<Q', data, off)[0]
print(f"qword at rva: {q:#x}")
for i in range(8):
    qq = struct.unpack_from('<Q', data, off + i*8)[0]
    print(f"  [{i}] {qq:#x} rva? {qq-imagebase:#x}") if qq >= imagebase and qq < imagebase+sizeimage else print(f"  [{i}] {qq:#x}")

# Also dump the qword at [0x15AD910] if its target is a pointer too
