#!/usr/bin/env python3
"""Inspect full_mem_early.bin: find DER moduli, provider_id, known modulus heads."""
import os, struct

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')

def load(fname):
    path = os.path.join(tmp, fname)
    data = open(path, 'rb').read()
    pos = 0
    count = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    regions = []
    for i in range(count):
        off = struct.unpack('<Q', data[pos:pos+8])[0]; pos += 8
        ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
        regions.append((off, data[pos:pos+ln])); pos += ln
    return regions

regions = load('full_mem_early.bin')
print(f'full_mem_early.bin: {len(regions)} regions, total {sum(len(r) for _, r in regions)} bytes')

# DER modulus INTEGERs
hits = []
for ri, (off, reg) in enumerate(regions):
    for i in range(len(reg) - 4):
        if reg[i] == 0x02 and reg[i+1] == 0x82 and reg[i+2] == 0x01 and reg[i+3] == 0x01:
            if i + 4 + 257 <= len(reg) and reg[i+4] == 0x00:
                hits.append((ri, off + i, reg[i+5:i+13].hex()))
print(f'DER 2048-bit modulus INTEGERs: {len(hits)}')
for h in hits[:20]:
    print(f'  region[{h[0]}] abs=0x{h[1]:x} head={h[2]}')

# provider_id marker
marker = b'\x3a\x16license.widevine.com'
cnt = 0
for ri, (off, reg) in enumerate(regions):
    start = 0
    while True:
        j = reg.find(marker, start)
        if j < 0: break
        cnt += 1
        print(f'  provider_id marker region[{ri}] abs=0x{off+j:x}')
        start = j + 1
print(f'provider_id markers: {cnt}')

# Known modulus heads from earlier runs (raw 256-byte values)
known = {
    'a9ff9c7f451e70a8': bytes.fromhex('a9ff9c7f451e70a8'),
    'da0ee6998dcea3e3': bytes.fromhex('da0ee6998dcea3e3'),
    'f29b8be52b622a4e': bytes.fromhex('f29b8be52b622a4e'),
    'a602979a6034d815': bytes.fromhex('a602979a6034d815'),
    'cda012ccc4ccf81b': bytes.fromhex('cda012ccc4ccf81b'),
}
for name, head in known.items():
    found = []
    for ri, (off, reg) in enumerate(regions):
        start = 0
        while True:
            j = reg.find(head, start)
            if j < 0: break
            found.append((ri, off + j))
            start = j + 1
    print(f'modulus head {name}: {len(found)} raw hits {[(r, hex(a)) for r, a in found[:10]]}')
