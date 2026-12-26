#!/usr/bin/env python3
"""Find the device RSA-1024 modulus in full_mem_early.bin via PSS-SHA1 signature oracle."""
import os, struct, hashlib, sys
import pywidevine.license_protocol_pb2 as p

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')
def rd(name):
    path = os.path.join(tmp, name)
    return open(path, 'rb').read() if os.path.exists(path) else None

# Get the signed message and signature from challenge_round1.bin
ch = rd('challenge_round1.bin')
sm = p.SignedMessage(); sm.ParseFromString(ch)
lr = p.LicenseRequest(); lr.ParseFromString(sm.msg)
msg = sm.msg  # raw LicenseRequest bytes (as signed)
sig = sm.signature
print(f'msg len={len(msg)} sig len={len(sig)} sig head={sig[:16].hex()}')

# PSS: M = 0x00*8 || SHA1(msg); H = SHA1(M); valid EM ends with H (last 20 bytes)
mhash = hashlib.sha1(msg).digest()
H = hashlib.sha1(b'\x00' * 8 + mhash).digest()
print(f'H (expected EM tail) = {H.hex()}')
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

found = []
for ri, (off, reg) in enumerate(regions):
    print(f'  region[{ri}] off=0x{off:x} len={len(reg)} ...', flush=True)
    for endian in ('little', 'big'):
        for i in range(0, len(reg) - 128 + 1, 8):
            chunk = reg[i:i+128]
            # Filters: 1024-bit (top byte >= 0x80) and odd (bottom bit set)
            if endian == 'little':
                if chunk[-1] < 0x80 or (chunk[0] & 1) == 0: continue
            else:
                if chunk[0] < 0x80 or (chunk[-1] & 1) == 0: continue
            n = int.from_bytes(chunk, endian)
            if s >= n: continue
            em = pow(s, 65537, n).to_bytes(128, 'big')
            if em[0] != 0: continue
            if em[-20:] != H: continue
            print(f'  *** CANDIDATE region[{ri}] abs=0x{off+i:x} ({endian}) n head={chunk[:8].hex()}')
            found.append((ri, off + i, endian, n))
    print(f'    done region[{ri}]: {len(found)} candidates so far', flush=True)

print(f'\nTotal candidates: {len(found)}')
for ri, abs_off, endian, n in found:
    print(f'  region[{ri}] abs=0x{abs_off:x} ({endian}) n={n.to_bytes(128, "big").hex()}')
    # Full PSS verification
    from Crypto.PublicKey import RSA
    from Crypto.Signature import pss
    from Crypto.Hash import SHA1
    pub = RSA.construct((n, 65537))
    try:
        pss.new(pub).verify(msg_hash=SHA1.new(msg), signature=sig)
        print(f'    *** FULL PSS VERIFY OK ***')
    except Exception as ex:
        print(f'    full verify failed: {ex}')
