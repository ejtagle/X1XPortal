#!/usr/bin/env python3
# scan_crypto_ops.py — locate OpenSSL/CRYPTOGAMS crypto kernels in .text via opcode patterns.
import struct, sys
path = sys.argv[1] if len(sys.argv) > 1 else r'C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll'
d = open(path, 'rb').read()
pe = struct.unpack_from('<I', d, 0x3c)[0]
nsec = struct.unpack_from('<H', d, pe+6)[0]
optsz = struct.unpack_from('<H', d, pe+20)[0]
sec = pe+24+optsz
text = None
for i in range(nsec):
    o = sec+i*40
    name = d[o:o+8].rstrip(b'\x00').decode('latin1')
    if name == '.text':
        va = int.from_bytes(d[o+12:o+16],'little'); rs = int.from_bytes(d[o+16:o+20],'little'); rp = int.from_bytes(d[o+20:o+24],'little')
        text = (va, rs, rp)
va, rs, rp = text
body = d[rp:rp+rs]
print(f'.text vaddr=0x{va:x} rawsz={rs} rawptr=0x{rp:x}')

pats = {
    'AESENC      66 0F 38 DC': bytes([0x66,0x0f,0x38,0xdc]),
    'AESENCLAST  66 0F 38 DD': bytes([0x66,0x0f,0x38,0xdd]),
    'AESDEC      66 0F 38 DE': bytes([0x66,0x0f,0x38,0xde]),
    'AESDECLAST  66 0F 38 DF': bytes([0x66,0x0f,0x38,0xdf]),
    'ADCX        66 0F 38 F6': bytes([0x66,0x0f,0x38,0xf6]),
    'ADOX        66 0F 38 F7': bytes([0x66,0x0f,0x38,0xf7]),
    'MULX r64    F3 REX 0F BC': None,  # handled specially
}
def find_all(pat):
    out = []
    i = body.find(pat)
    while i != -1:
        out.append(i)
        i = body.find(pat, i+1)
    return out

for label, pat in pats.items():
    if pat is None: continue
    offs = find_all(pat)
    if offs:
        # cluster summary: group into runs within 64KB
        clusters = []
        start = prev = offs[0]
        for o in offs[1:]:
            if o - prev > 65536:
                clusters.append((start, prev)); start = o
            prev = o
        clusters.append((start, prev))
        print(f'{label}: count={len(offs)} clusters={len(clusters)}')
        for a,b in clusters[:8]:
            print(f'    cluster file_off 0x{rp+a:x}-0x{rp+b:x} (vaddr 0x{va+a:x}-0x{va+b:x}) span={(b-a)//1024}KB n={sum(1 for o in offs if a<=o<=b)}')
    else:
        print(f'{label}: count=0')

# MULX (f3 48/4c 0f bc/be) rough scan
mulx = []
i = 0
while True:
    i = body.find(b'\xf3', i)
    if i == -1: break
    if i+4 < len(body) and body[i+1] in (0x48,0x4c,0x49,0x4d) and body[i+2]==0x0f and body[i+3] in (0xbc,0xbe):
        mulx.append(i)
    i += 1
print(f'MULX-ish: count={len(mulx)}')
if mulx:
    print('   first file_offs:', [hex(rp+o) for o in mulx[:10]])
