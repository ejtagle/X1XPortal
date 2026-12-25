import struct, json, os

def rv(b, p):
    r = 0; s = 0
    while True:
        x = b[p]; p += 1; r |= (x & 0x7f) << s; s += 7
        if not x & 0x80: return r, p

def pf(b):
    p = 0; out = []
    while p < len(b):
        k, p = rv(b, p); f = k >> 3; w = k & 7
        if w == 0: v, p = rv(b, p); out.append((f, w, v))
        elif w == 2:
            l, p = rv(b, p); v = b[p:p+l]; p += l; out.append((f, w, v))
        elif w == 1: v = struct.unpack_from('<Q', b, p)[0]; p += 8; out.append((f, w, v))
        elif w == 5: v = struct.unpack_from('<I', b, p)[0]; p += 4; out.append((f, w, v))
        else: break
    return out

base = r'G:\workspace\X1XPortal\tools\CdmTest\bin\Release\net8.0\cdm_dump'
lic = open(os.path.join(base, 'license_round1.bin'), 'rb').read()
sm = pf(lic); lm = next(v for f, w, v in sm if f == 2)
keys = {}
for f, w, v in pf(lm):
    if f == 3:
        kc = pf(v); d = {}
        for a, b, c in kc: d.setdefault(a, []).append(c)
        if d.get(4, [0])[0] == 2:
            label = d.get(12, [b'?'])[0].decode()
            keys[label] = (d.get(1, [b''])[0].hex(), d.get(3, [b''])[0].hex())
for k, v in keys.items(): print(k, v[0], v[1][:64])
json.dump(keys, open(os.path.join(os.environ['TEMP'], 'wv_keys.json'), 'w'))

seg = open(os.path.join(os.environ['TEMP'], 'loop_seg_encrypted.mp4'), 'rb').read()
def box(data, start, end, typ):
    i = start
    while i + 8 <= end:
        sz = struct.unpack_from('>I', data, i)[0]
        t = data[i+4:i+8].decode('latin1')
        if t == typ: return i
        if sz < 8: break
        i += sz
    return -1
moof = box(seg, 0, len(seg), 'moof'); ms = struct.unpack_from('>I', seg, moof)[0]
mdat = box(seg, moof+ms, len(seg), 'mdat'); md = struct.unpack_from('>I', seg, mdat)[0]
mdat_data = mdat + 8
# find traf, trun, senc
trun = senc = -1
o = moof + 8
while o + 8 <= moof + ms:
    sz = struct.unpack_from('>I', seg, o)[0]; t = seg[o+4:o+8].decode('latin1')
    if t == 'traf':
        co = o + 8
        while co + 8 <= o + sz:
            cs = struct.unpack_from('>I', seg, co)[0]; ct = seg[co+4:co+8].decode('latin1')
            if ct == 'trun': trun = co
            if ct == 'senc': senc = co
            if cs < 8: break
            co += cs
    if sz < 8: break
    o += sz
flags = (seg[trun+9] << 16) | (seg[trun+10] << 8) | seg[trun+11]
count = struct.unpack_from('>I', seg, trun+12)[0]
p = trun + 16
if flags & 1: p += 4
if flags & 4: p += 4
sizes = []
for i in range(count):
    if flags & 0x100: p += 4
    if flags & 0x200: sizes.append(struct.unpack_from('>I', seg, p)[0]); p += 4
    if flags & 0x400: p += 4
    if flags & 0x800: p += 4
print('samples', count, 'first', sizes[:3], 'mdat_payload', md-8)
# senc parse
senc_size = struct.unpack_from('>I', seg, senc)[0]
senc_ver = seg[senc+8]; senc_flags = (seg[senc+9]<<16)|(seg[senc+10]<<8)|seg[senc+11]
sp = senc + 16
senc_count = struct.unpack_from('>I', seg, senc+12)[0]
spans = []
cur = mdat_data
for i in range(senc_count):
    iv = seg[sp:sp+8]; sp += 8
    sc = struct.unpack_from('>H', seg, sp)[0]; sp += 2
    offs = []
    rel = 0
    for j in range(sc):
        c = struct.unpack_from('>H', seg, sp)[0]; sp += 2
        e = struct.unpack_from('>I', seg, sp)[0]; sp += 4
        rel += c
        if e: offs.append((cur + rel, e))
        rel += e
    spans.append({'i': i, 'iv': iv.hex(), 'offs': offs})
    cur += sizes[i]
print('senc version', senc_ver, 'flags', hex(senc_flags), 'count', senc_count)
print('first spans', spans[0])
json.dump(spans, open(os.path.join(os.environ['TEMP'], 'wv_spans.json'), 'w'))
print('ok')
