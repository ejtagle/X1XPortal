#!/usr/bin/env python3
# sanity_dump.py — verify the memdump contains known CDM data (pipeline sanity)
# and probe for Widevine crypto material.
import re, sys
e9 = open('e9_qemu.bin', 'rb').read()
m = re.search(rb'CHALLENGE_HEX:([0-9a-fA-F]+)', e9)
ch = bytes.fromhex(m.group(1).decode()) if m else b''
print('challenge len:', len(ch), 'head:', ch[:16].hex())
dump = open('memdump.bin', 'rb').read()
print('dump len:', len(dump))

def find(name, needle):
    i = dump.find(needle)
    loc = ('FOUND @0x%x' % i) if i >= 0 else 'not found'
    print(f'{name}: {loc}  ({needle[:12].hex()}...)')

if ch:
    find('challenge[0:32]', ch[:32])
    find('challenge[100:132]', ch[100:132])
    find('challenge[-32:]', ch[-32:])
find('provider 3a16+license.widevine.com', bytes.fromhex('3a16') + b'license.widevine.com')
find('string widevine', b'widevine')
find('string Widevine', b'Widevine')
find('service cert serial 1705b917', bytes.fromhex('1705b917'))

# Entropy probe: slide 4KB windows, report the highest-entropy regions (potential
# encrypted key blobs / white-box material). Sample every 4KB across the dump.
import math, collections
def entropy(b):
    if not b: return 0.0
    c = collections.Counter(b); n = len(b)
    return -sum((v/n)*math.log2(v/n) for v in c.values())
best = []
step = 4096
for off in range(0, min(len(dump), 0x20004000), step):
    w = dump[off:off+step]
    if len(w) < step: break
    e = entropy(w)
    best.append((e, off))
best.sort(reverse=True)
print('\nTop-12 highest-entropy 4KB windows (guest offset -> entropy):')
for e, off in best[:12]:
    print(f'  0x{off:08x}  H={e:.3f}  head={dump[off:off+16].hex()}')
