import struct, sys, os

init_path = os.path.join(os.environ['TEMP'], 'loop_init.mp4')
seg_path = os.path.join(os.environ['TEMP'], 'loop_seg.mp4')
out_path = os.path.join(os.environ['TEMP'], 'loop_sample0.264')

init = open(init_path, 'rb').read()
seg = open(seg_path, 'rb').read()

# find avcC in the clear init
i = init.find(b'avcC')
print('avcC at', i - 4)
p = i + 4
version = init[p]; profile = init[p+1]; compat = init[p+2]; level = init[p+3]
p += 4
nalLenSize = (init[p] & 3) + 1; p += 1
numSps = init[p] & 0x1f; p += 1
print('avcC: version', version, 'profile', profile, 'compat', compat, 'level', level, 'nalLenSize', nalLenSize, 'numSps', numSps)
sps = []
for _ in range(numSps):
    l = struct.unpack_from('>H', init, p)[0]; p += 2
    sps.append(init[p:p+l]); p += l
    print('  SPS len', l, sps[-1][:8].hex())
numPps = init[p]; p += 1
pps = []
for _ in range(numPps):
    l = struct.unpack_from('>H', init, p)[0]; p += 2
    pps.append(init[p:p+l]); p += l
    print('  PPS len', l, pps[-1][:8].hex())

# locate moof/mdat
def find_box(data, start, end, typ):
    i = start
    while i + 8 <= end:
        sz = struct.unpack_from('>I', data, i)[0]
        t = data[i+4:i+8].decode('latin1')
        if sz < 8: return -1
        if t == typ: return i
        i += sz
    return -1

moof = find_box(seg, 0, len(seg), 'moof')
ms = struct.unpack_from('>I', seg, moof)[0]
mdat = find_box(seg, moof + ms, len(seg), 'mdat')
md = struct.unpack_from('>I', seg, mdat)[0]
mdat_data = mdat + 8
mdat_payload = md - 8

# parse tfhd/trun to get first sample size (simple approach: use trun flags same as code)
# locate traf then trun
o = moof + 8
trun = -1
while o + 8 <= moof + ms:
    sz = struct.unpack_from('>I', seg, o)[0]
    t = seg[o+4:o+8].decode('latin1')
    if t == 'traf':
        co = o + 8
        while co + 8 <= o + sz:
            cs = struct.unpack_from('>I', seg, co)[0]
            ct = seg[co+4:co+8].decode('latin1')
            if ct == 'trun': trun = co
            if cs < 8: break
            co += cs
    if sz < 8: break
    o += sz
print('trun at', trun)
flags = (seg[trun+9] << 16) | (seg[trun+10] << 8) | seg[trun+11]
print('trun flags', hex(flags))
count = struct.unpack_from('>I', seg, trun + 12)[0]
p = trun + 16
if flags & 1: p += 4
if flags & 4: p += 4
sizes = []
for i in range(count):
    if flags & 0x100: p += 4
    if flags & 0x200:
        sizes.append(struct.unpack_from('>I', seg, p)[0]); p += 4
    if flags & 0x400: p += 4
    if flags & 0x800: p += 4
print('sample0 size', sizes[0], 'mdat_payload', mdat_payload)

out = bytearray()
for sp in sps: out += b'\x00\x00\x00\x01' + sp
for pp in pps: out += b'\x00\x00\x00\x01' + pp
cur = mdat_data
for si, sz0 in enumerate(sizes):
    s0 = seg[cur:cur+sz0]
    cur += sz0
    q = 0; n = 0; bad = 0
    while q + 4 <= len(s0):
        ln = struct.unpack_from('>I', s0, q)[0]; q += 4
        if ln == 0 or q + ln > len(s0):
            bad = 1; break
        out += b'\x00\x00\x00\x01' + s0[q:q+ln]; q += ln; n += 1
    if si == 0:
        print('sample0 nals', n, 'end', q, 'len', sz0, 'bad', bad)
    if bad: print('bad at sample', si); break
print('converted samples', len(sizes), 'total annexb', len(out))
open(out_path, 'wb').write(out)
print('wrote', out_path, len(out))
