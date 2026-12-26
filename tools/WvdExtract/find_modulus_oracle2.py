#!/usr/bin/env python3
"""Find device modulus via signature oracle, trying PSS-SHA1, PSS-SHA256 and PKCS#1 v1.5."""
import os, struct, hashlib
import pywidevine.license_protocol_pb2 as p

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')
def rd(name):
    path = os.path.join(tmp, name)
    return open(path, 'rb').read() if os.path.exists(path) else None

ch = rd('challenge_round1.bin')
sm = p.SignedMessage(); sm.ParseFromString(ch)
msg = sm.msg
sig = sm.signature
print(f'msg len={len(msg)} sig len={len(sig)}')

sha1_h = hashlib.sha1(msg).digest()
sha256_h = hashlib.sha256(msg).digest()
pss_sha1_H = hashlib.sha1(b'\x00' * 8 + sha1_h).digest()
pss_sha256_H = hashlib.sha256(b'\x00' * 8 + sha256_h).digest()
# PKCS#1 v1.5 DigestInfo prefixes
di_sha1 = bytes.fromhex('3021300906052b0e03021a05000414') + sha1_h
di_sha256 = bytes.fromhex('3031300d060960864801650304020105000420') + sha256_h
s = int.from_bytes(sig, 'big')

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
print(f'{len(regions)} regions, {sum(len(r) for _, r in regions)} bytes')

def check_pkcs1(em):
    if em[0] != 0 or em[1] != 1: return None
    # PS of 0xFF, then 0x00, then DigestInfo
    i = 2
    while i < len(em) and em[i] == 0xFF: i += 1
    if i >= len(em) or em[i] != 0: return None
    di = em[i+1:]
    if di == di_sha1: return 'PKCS1-SHA1'
    if di == di_sha256: return 'PKCS1-SHA256'
    return None

found = []
for ri, (off, reg) in enumerate(regions):
    for endian in ('little', 'big'):
        for i in range(0, len(reg) - 128 + 1, 8):
            chunk = reg[i:i+128]
            if endian == 'little':
                if chunk[-1] < 0x80 or (chunk[0] & 1) == 0: continue
            else:
                if chunk[0] < 0x80 or (chunk[-1] & 1) == 0: continue
            n = int.from_bytes(chunk, endian)
            if s >= n: continue
            em = pow(s, 65537, n).to_bytes(128, 'big')
            scheme = None
            if em[0] == 0 and em[-20:] == pss_sha1_H: scheme = 'PSS-SHA1'
            elif em[0] == 0 and em[-32:] == pss_sha256_H: scheme = 'PSS-SHA256'
            else: scheme = check_pkcs1(em)
            if scheme:
                print(f'  *** {scheme} region[{ri}] abs=0x{off+i:x} ({endian})', flush=True)
                found.append((ri, off + i, endian, n, scheme))
    print(f'done region[{ri}]: {len(found)} candidates', flush=True)

print(f'\nTotal candidates: {len(found)}')
for ri, abs_off, endian, n, scheme in found:
    print(f'  {scheme} region[{ri}] abs=0x{abs_off:x} ({endian}) n={n.to_bytes(128, "big").hex()}')
