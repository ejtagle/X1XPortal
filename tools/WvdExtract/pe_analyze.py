#!/usr/bin/env python3
# pe_analyze.py — PE section entropy + high-entropy blob map for a widevinecdm.dll.
# Compares protection structure across CDM versions (is .rdata encrypted at rest?).
import math, collections, struct, sys

def H(b):
    c = collections.Counter(b); n = len(b)
    return -sum((v / n) * math.log2(v / n) for v in c.values()) if n else 0.0

def main():
    path = sys.argv[1]
    d = open(path, 'rb').read()
    print(f'file: {path}')
    print(f'size: {len(d)} bytes ({len(d)/1048576:.1f} MB)')
    pe = struct.unpack_from('<I', d, 0x3c)[0]
    nsec = struct.unpack_from('<H', d, pe + 6)[0]
    optsz = struct.unpack_from('<H', d, pe + 20)[0]
    sec = pe + 24 + optsz
    print('sections:')
    for i in range(nsec):
        o = sec + i * 40
        name = d[o:o+8].rstrip(b'\x00').decode('latin1')
        vs = int.from_bytes(d[o+8:o+12], 'little')
        va = int.from_bytes(d[o+12:o+16], 'little')
        rs = int.from_bytes(d[o+16:o+20], 'little')
        rp = int.from_bytes(d[o+20:o+24], 'little')
        body = d[rp:rp+rs]
        print(f'  {name:9s} vaddr=0x{va:07x} rawsz={rs:>9} H={H(body):.3f}')
    # whole-file high-entropy runs >= 16KB (4KB steps)
    runs = []; cur = None; STEP = 4096
    for off in range(0, len(d) - STEP, STEP):
        e = H(d[off:off+STEP])
        if e >= 7.99:
            cur = [off, off+STEP] if cur is None else [cur[0], off+STEP]
        else:
            if cur and cur[1]-cur[0] >= 16384: runs.append(tuple(cur))
            cur = None
    if cur and cur[1]-cur[0] >= 16384: runs.append(tuple(cur))
    print(f'high-entropy(>=7.99) runs >=16KB: {len(runs)}')
    for a, b in runs[:12]:
        print(f'  file_off=0x{a:x}-0x{b:x} size={(b-a)//1024}KB head={d[a:a+16].hex()}')

if __name__ == '__main__':
    main()
