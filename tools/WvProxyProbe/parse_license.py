import os

def rv(b, p):
    r = 0; s = 0
    while True:
        x = b[p]; p += 1; r |= (x & 0x7f) << s; s += 7
        if not x & 0x80: return r, p

def fields(b):
    p = 0; out = []
    while p < len(b):
        try:
            tag, p = rv(b, p)
        except Exception: break
        f = tag >> 3; w = tag & 7
        if w == 0: v, p = rv(b, p); out.append((f, w, v))
        elif w == 2:
            l, p = rv(b, p); out.append((f, w, b[p:p+l])); p += l
        elif w == 5: out.append((f, w, b[p:p+4])); p += 4
        elif w == 1: out.append((f, w, b[p:p+8])); p += 8
        else: break
    return out

for fn in ('wvproxy_round1.bin',):
    path = os.path.join(os.environ['TEMP'], fn)
    if not os.path.exists(path): print('missing', path); continue
    b = open(path, 'rb').read()
    f = fields(b)
    print(fn, 'top fields:', [(x[0], x[1], (x[2].__len__() if isinstance(x[2], (bytes,)) else x[2])) for x in f])
    for fn_, w, v in f:
        if w == 2 and fn_ == 2:
            inner = fields(v)
            for a, ww, vv in inner:
                if ww == 0: print('  license field', a, '=', vv)
                elif ww == 2: print('  license field', a, 'len', len(vv), vv[:40])
