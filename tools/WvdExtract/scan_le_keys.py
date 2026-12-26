#!/usr/bin/env python3
"""Scan wide mem_regions for little-endian (BoringSSL limb) p/d against each modulus."""
import os, struct, sys

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')

def load_regions(fname):
    path = os.path.join(tmp, fname)
    if not os.path.exists(path):
        print(f'{fname}: missing'); return []
    data = open(path, 'rb').read()
    pos = 0
    if len(data) < 4: print(f'{fname}: empty'); return []
    count = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    regions = []
    for i in range(count):
        if pos + 12 > len(data): break
        off = struct.unpack('<Q', data[pos:pos+8])[0]; pos += 8
        ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
        regions.append((off, data[pos:pos+ln])); pos += ln
    return regions

def find_moduli(reg):
    """Yield (index, n_int) for 02 82 01 01 INTEGERs of length 257."""
    out = []
    for i in range(len(reg) - 5):
        if reg[i] == 0x02 and reg[i+1] == 0x82 and reg[i+2] == 0x01 and reg[i+3] == 0x01:
            # length bytes: 02 82 01 01 -> len = 0x0101 = 257; value at i+4
            if i + 4 + 257 <= len(reg):
                val = reg[i+4:i+4+257]
                n = int.from_bytes(val, 'big')
                if n.bit_length() == 2048:
                    out.append((i, n))
    return out

def scan_region(reg, n, e=65537):
    found = {}
    # --- p: 128-byte LE (and BE) windows, step 8 ---
    for endian in ('little', 'big'):
        for i in range(0, len(reg) - 128 + 1, 8):
            chunk = reg[i:i+128]
            if endian == 'little':
                if chunk[-1] < 0x80: continue  # top bit must be set for 1024 bits
            else:
                if chunk[0] < 0x80: continue
            val = int.from_bytes(chunk, endian)
            if val > 1 and n % val == 0:
                q = n // val
                if q.bit_length() >= 1000:
                    found.setdefault('p', []).append((i, endian, val, q))
                    print(f'  *** p candidate at {i} ({endian}): p={val.bit_length()} bits, q={q.bit_length()} bits')
    # --- d: 256-byte LE (and BE) windows, step 8, round-trip verify ---
    m = 12345678901234567890123456789
    m = m % n
    target = pow(m, e, n)
    for endian in ('little', 'big'):
        for i in range(0, len(reg) - 256 + 1, 8):
            chunk = reg[i:i+256]
            if endian == 'little':
                if chunk[-1] < 0x80: continue
            else:
                if chunk[0] < 0x80: continue
            d = int.from_bytes(chunk, endian)
            if d <= 1: continue
            if pow(target, d, n) == m:
                found.setdefault('d', []).append((i, endian, d))
                print(f'  *** d candidate at {i} ({endian}): d={d.bit_length()} bits')
    return found

for fname in ('mem_regions_early.bin', 'mem_regions.bin'):
    regions = load_regions(fname)
    print(f'\n{fname}: {len(regions)} regions')
    for ri, (off, reg) in enumerate(regions):
        mods = find_moduli(reg)
        print(f'  region[{ri}] off=0x{off:x} len={len(reg)} moduli={len(mods)}')
        for (mi, n) in mods:
            print(f'    modulus at {mi}: n head={n.to_bytes(256, "big")[:8].hex()}')
            res = scan_region(reg, n)
            if res:
                print(f'    FOUND in region[{ri}] modulus@{mi}: { {k: len(v) for k, v in res.items()} }')
            else:
                print(f'    no p/d found for modulus@{mi}')
