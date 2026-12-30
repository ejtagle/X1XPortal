#!/usr/bin/env python3
# scan_aes_callers.py — find direct call/jmp callers AND pointer refs into the AES-NI kernel cluster.
import struct, sys
path = sys.argv[1] if len(sys.argv) > 1 else r'C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll'
d = open(path, 'rb').read()
pe = struct.unpack_from('<I', d, 0x3c)[0]
nsec = struct.unpack_from('<H', d, pe+6)[0]
optsz = struct.unpack_from('<H', d, pe+20)[0]
sec = pe+24+optsz
secs = []
for i in range(nsec):
    o = sec+i*40
    name = d[o:o+8].rstrip(b'\x00').decode('latin1')
    va = int.from_bytes(d[o+12:o+16],'little'); vs=int.from_bytes(d[o+8:o+12],'little')
    rs = int.from_bytes(d[o+16:o+20],'little'); rp = int.from_bytes(d[o+20:o+24],'little')
    secs.append((name, va, vs, rs, rp))
text = next(s for s in secs if s[0]=='.text')
tva, trs, trp = text[1], text[3], text[4]
body = d[trp:trp+trs]

# AES-NI kernel cluster (vaddr range) from scan_crypto_ops
LO, HI = 0x1389a, 0x15d98

# (a) direct E8/E9 rel32 callers landing in cluster
callers = []
for i in range(len(body)-5):
    b = body[i]
    if b in (0xE8, 0xE9):
        rel = struct.unpack_from('<i', body, i+1)[0]
        tgt = tva + i + 5 + rel
        if LO <= tgt <= HI:
            callers.append((tva+i, tgt))
ext = [(cv, tv) for cv, tv in callers if not (LO <= cv <= HI)]
print(f'direct call/jmp into AES cluster: {len(callers)} (EXTERNAL callers outside cluster: {len(ext)})')
for cv, tv in ext[:25]:
    print(f'   EXTERNAL caller vaddr=0x{cv:x} -> 0x{tv:x}')

# (b) qword pointer refs anywhere (.data/.rdata/.rsrc etc.) pointing into cluster
ptrs = []
for name, va, vs, rs, rp in secs:
    if name == '.text': continue
    blob = d[rp:rp+rs]
    for off in range(0, len(blob)-8, 4):
        q = struct.unpack_from('<Q', blob, off)[0]
        if LO <= q <= HI:
            ptrs.append((name, va+off, q))
print(f'\nqword pointer refs into AES cluster (non-.text): {len(ptrs)}')
for nm, pv, q in ptrs[:20]:
    print(f'   {nm} @0x{pv:x} -> 0x{q:x}')
