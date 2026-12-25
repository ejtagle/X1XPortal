import struct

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
lic = open(base + r'\license_round1.bin', 'rb').read()
sm = pf(lic)
lm = next(v for f, w, v in sm if f == 2)
print('license fields:')
for f, w, v in pf(lm):
    if f == 1:
        print('  LicenseIdentification:')
        for a, b, c in pf(v): print('   ', a, b, (c.hex() if isinstance(c, bytes) else c))
    elif f == 2:
        print('  Policy:', [(a, c) for a, b, c in pf(v)])
    elif f == 3:
        kc = pf(v)
        d = {}
        for a, b, c in kc: d.setdefault(a, []).append(c)
        print('  KeyContainer type=', d.get(4), 'label=', d.get(12), 'id=', d.get(1, [b''])[0].hex() if d.get(1) else None,
              'keylen=', len(d.get(3, [b''])[0]) if d.get(3) else None)
        print('    fields:', sorted(d.keys()))
    else:
        print('  field', f, w, (v.hex()[:80] if isinstance(v, bytes) else v))
