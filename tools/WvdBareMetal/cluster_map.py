#!/usr/bin/env python3
# cluster_map.py — map contiguous high-entropy regions in memdump.bin (candidate
# encrypted-key blobs / white-box tables) and peek at their structure.
import math, collections, sys
dump = open('memdump.bin', 'rb').read()
N = min(len(dump), 0x20004000)
def entropy(b):
    if len(b) < 16: return 0.0
    c = collections.Counter(b); n = len(b)
    return -sum((v/n)*math.log2(v/n) for v in c.values())
STEP = 1024
# classify each 1KB window
hi = []
for off in range(0, N, STEP):
    w = dump[off:off+STEP]
    if len(w) < STEP: break
    e = entropy(w)
    hi.append((off, e))
# contiguous runs of H >= 7.9
THRESH = 7.9
runs = []
cur = None
for off, e in hi:
    if e >= THRESH:
        if cur is None: cur = [off, off+STEP]
        else: cur[1] = off+STEP
    else:
        if cur is not None and cur[1]-cur[0] >= 8*1024:  # runs >= 8KB
            runs.append(tuple(cur))
        cur = None
if cur is not None and cur[1]-cur[0] >= 8*1024:
    runs.append(tuple(cur))
runs.sort(key=lambda r: r[1]-r[0], reverse=True)
print(f'High-entropy (H>={THRESH}) contiguous runs >= 8KB: {len(runs)}')
tot = sum(r[1]-r[0] for r in runs)
print(f'Total high-entropy bytes: {tot} ({tot/1048576:.1f} MB)')
for a, b in runs[:15]:
    print(f'  0x{a:08x}-0x{b:08x}  size={(b-a)/1024:.0f}KB  head={dump[a:a+24].hex()}')
# For the largest run, check periodicity / structure (white-box tables often have
# repeated block sizes; encrypted blobs look uniformly random).
if runs:
    a, b = runs[0]
    seg = dump[a:min(b, a+(1<<20))]
    print(f'\nLargest run 0x{a:08x}: first 64B = {seg[:64].hex()}')
    # byte-value histogram flatness (random vs structured)
    c = collections.Counter(seg[:65536])
    vals = sorted(c.values())
    print(f'  64KB hist: min={vals[0]} max={vals[-1]} mean={sum(vals)/len(vals):.0f} distinct={len(c)}')
