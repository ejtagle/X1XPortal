#!/usr/bin/env python3
"""Dump all regions and find RSA private key components by size analysis."""
import os, struct
from Crypto.Cipher import AES, PKCS1_OAEP
from Crypto.PublicKey import RSA
from Crypto.Util import Padding
import pywidevine.license_protocol_pb2 as p

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')
def rd(name):
    path = os.path.join(tmp, name)
    return open(path, 'rb').read() if os.path.exists(path) else None

data = rd('mem_regions.bin')
pos = 0
count = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
regions = []
for i in range(count):
    off = struct.unpack('<Q', data[pos:pos+8])[0]; pos += 8
    ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    regions.append((off, data[pos:pos+ln])); pos += ln

def read_len(b, p):
    if (b[p] & 0x80) == 0:
        return b[p], p + 1
    n = b[p] & 0x7f
    if n == 1: return b[p+1], p + 2
    if n == 2: return (b[p+1] << 8) | b[p+2], p + 3
    if n == 3: return (b[p+1] << 16) | (b[p+2] << 8) | b[p+3], p + 4
    raise ValueError("bad length")

# Dump each region and analyze
for idx, (off, reg) in enumerate(regions):
    print(f"\n{'='*80}")
    print(f"region[{idx}] off=0x{off:x} len={len(reg)}")
    print('='*80)
    
    # Hex dump first 512 bytes
    print("Hex dump (first 512 bytes):")
    for i in range(0, min(len(reg), 512), 16):
        row = reg[i:i+16]
        hexs = ' '.join(f'{b:02x}' for b in row)
        print(f'  {i:04x}: {hexs}')
    
    # Try to parse as a sequence of TLVs
    print("\nTLV parse:")
    p = 0
    tlv_count = 0
    while p < len(reg) and tlv_count < 20:
        tag = reg[p]
        p += 1
        try:
            ln, p = read_len(reg, p)
        except Exception:
            break
        if p + ln > len(reg): 
            ln = len(reg) - p
        val = reg[p:p+ln]
        p += ln
        tlv_count += 1
        
        if tag == 0x02:  # INTEGER
            bits = int.from_bytes(val, 'big').bit_length() if val else 0
            print(f"  INTEGER len={ln} bits={bits} head={val[:8].hex()}")
        elif tag == 0x30:  # SEQUENCE
            print(f"  SEQUENCE len={ln} head={val[:8].hex()}")
        elif tag == 0x03:  # BIT STRING
            print(f"  BITSTRING len={ln} head={val[:8].hex()}")
        elif tag == 0xa3:  # [3]
            print(f"  [3] len={ln} head={val[:8].hex()}")
        else:
            print(f"  tag=0x{tag:02x} len={ln} head={val[:8].hex()}")
