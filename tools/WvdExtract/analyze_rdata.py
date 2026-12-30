#!/usr/bin/env python3
# analyze_rdata.py — characterize widevinecdm.dll's high-entropy .rdata / blobs:
# encrypted vs compressed vs structured; look for block structure, repeats, strings.
import math, collections, struct, sys, zlib

def H(b):
    c = collections.Counter(b); n = len(b)
    return -sum((v/n)*math.log2(v/n) for v in c.values()) if n else 0.0

path = sys.argv[1] if len(sys.argv) > 1 else r'C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll'
d = open(path, 'rb').read()
pe = struct.unpack_from('<I', d, 0x3c)[0]
nsec = struct.unpack_from('<H', d, pe+6)[0]
optsz = struct.unpack_from('<H', d, pe+20)[0]
sec = pe+24+optsz
rdata = None
for i in range(nsec):
    o = sec+i*40
    name = d[o:o+8].rstrip(b'\x00').decode('latin1')
    if name == '.rdata':
        va = int.from_bytes(d[o+12:o+16],'little'); rs = int.from_bytes(d[o+16:o+20],'little'); rp = int.from_bytes(d[o+20:o+24],'little')
        rdata = (va, rs, rp)
print(f'.rdata vaddr=0x{rdata[0]:x} rawsz={rdata[1]} rawptr=0x{rdata[2]:x} H={H(d[rdata[2]:rdata[2]+rdata[1]]):.4f}')

# per-256KB entropy across .rdata: uniform (encrypted) vs structured?
va, rs, rp = rdata
print('per-256KB entropy of .rdata:')
row = []
for off in range(0, rs, 262144):
    blk = d[rp+off:rp+min(off+262144, rs)]
    row.append(f'{H(blk):.3f}')
print('  ' + ' '.join(row))

# the 60KB blob at file offset 0x7c1000
blob_off = 0x7c1000
blob = d[blob_off:blob_off+61440]
print(f'\nblob @0x{blob_off:x} len={len(blob)} H={H(blob):.4f}')
print('  head64:', blob[:64].hex())
# repeated 16-byte blocks? (ECB / structure indicator)
blocks = collections.Counter(blob[i:i+16] for i in range(0, len(blob)-15, 16))
rep = [(b.hex(), c) for b, c in blocks.items() if c > 1]
print(f'  repeated 16B blocks (aligned): {len(rep)}')
# unaligned repeat check on first 4KB
sub = blob[:4096]
sb = collections.Counter(sub[i:i+16] for i in range(0, len(sub)-15))
print(f'  repeated 16B windows (unaligned, first 4KB): {sum(1 for c in sb.values() if c>1)}')
# compression attempts
for label, fn in [
    ('zlib', lambda b: zlib.decompress(b)),
    ('gzip', lambda b: zlib.decompress(b, 16+zlib.MAX_WBITS)),
    ('raw-deflate', lambda b: zlib.decompressobj(-zlib.MAX_WBITS).decompress(b)),
]:
    for target, tb in (('blob', blob), ('rdata-head', d[rp:rp+65536])):
        try:
            out = fn(tb)
            print(f'  {label}({target}) SUCCEEDED -> {len(out)} bytes head={out[:16].hex()}')
        except Exception:
            pass
# strings in .rdata (printable runs >=6)
import re
strings = [m.group().decode('latin1') for m in re.finditer(rb'[\x20-\x7e]{6,}', d[rp:rp+rs])]
print(f'\n.rdata printable strings (>=6): {len(strings)}; first 15:')
for s in strings[:15]:
    print('   ', s[:80])
