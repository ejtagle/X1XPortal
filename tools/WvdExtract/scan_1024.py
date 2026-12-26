#!/usr/bin/env python3
"""Check signature sizes and scan full_mem_early.bin for 1024-bit moduli."""
import os, struct
import pywidevine.license_protocol_pb2 as p

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')
def rd(name):
    path = os.path.join(tmp, name)
    return open(path, 'rb').read() if os.path.exists(path) else None

for fname in ('challenge_round0.bin', 'licence_round1.bin', 'challenge_round1.bin', 'licence_round2.bin'):
    raw = rd(fname)
    print(f'{fname}: {len(raw)} bytes, head={raw[:16].hex()}')
    if fname == 'challenge_round0.bin':
        print(f'  raw hex: {raw.hex()}')
        continue
    try:
        sm = p.SignedMessage(); sm.ParseFromString(raw)
        print(f'  SignedMessage type={sm.type} signature len={len(sm.signature)} session_key len={len(sm.session_key)}')
    except Exception as ex:
        print(f'  parse error: {ex}')

def load(fname):
    data = open(os.path.join(tmp, fname), 'rb').read()
    pos = 0
    count = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    regions = []
    for i in range(count):
        off = struct.unpack('<Q', data[pos:pos+8])[0]; pos += 8
        ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
        regions.append((off, data[pos:pos+ln])); pos += ln
    return regions

regions = load('full_mem_early.bin')
print(f'\nfull_mem_early.bin: {len(regions)} regions')

# Scan for INTEGERs of length 128-130 (possible 1024-bit moduli)
def read_len(b, p):
    if (b[p] & 0x80) == 0:
        return b[p], p + 1
    n = b[p] & 0x7f
    if n == 1: return b[p+1], p + 2
    if n == 2: return (b[p+1] << 8) | b[p+2], p + 3
    raise ValueError('bad')

print('\nINTEGERs with length 128-130 (1024-bit candidates):')
count = 0
for ri, (off, reg) in enumerate(regions):
    i = 0
    while i < len(reg):
        if reg[i] == 0x02:
            try:
                ln, p = read_len(reg, i + 1)
                if 128 <= ln <= 130 and p + ln <= len(reg):
                    val = reg[p:p+ln]
                    bits = int.from_bytes(val, 'big').bit_length()
                    if bits >= 1000:
                        print(f'  region[{ri}] abs=0x{off+i:x} len={ln} bits={bits} head={val[:8].hex()}')
                        count += 1
                        i = p + ln
                        continue
                i = max(p, i + 1)
            except Exception:
                i += 1
        else:
            i += 1
print(f'total: {count}')

# Also scan for any INTEGER followed by INTEGER 65537 (RSAPublicKey pair)
print('\nRSAPublicKey-like pairs (INTEGER ~1024 or ~2048 bits, then INTEGER 010001):')
count = 0
for ri, (off, reg) in enumerate(regions):
    i = 0
    while i + 8 <= len(reg):
        if reg[i] == 0x02:
            try:
                ln, p = read_len(reg, i + 1)
                if p + ln + 5 <= len(reg) and reg[p+ln] == 0x02 and reg[p+ln+1] == 0x03 and reg[p+ln+2:p+ln+5] == b'\x01\x00\x01':
                    val = reg[p:p+ln]
                    bits = int.from_bytes(val, 'big').bit_length()
                    if bits >= 1000:
                        print(f'  region[{ri}] abs=0x{off+i:x} modulus len={ln} bits={bits} head={val[:8].hex()} e=65537')
                        count += 1
                i = max(p + ln, i + 1)
            except Exception:
                i += 1
        else:
            i += 1
print(f'total pairs: {count}')
