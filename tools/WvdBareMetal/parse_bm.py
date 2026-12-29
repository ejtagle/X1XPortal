import sys
def varint(b,i):
    r=0;s=0
    while True:
        c=b[i]; i+=1; r|=(c&0x7f)<<s; s+=7
        if c<0x80: return r,i
def parse(b,depth=0):
    i=0; out=[]
    while i<len(b):
        try:
            k,i=varint(b,i); f=k>>3; w=k&7
            if w==0: v,i=varint(b,i); out.append((f,w,v))
            elif w==2:
                l,i=varint(b,i); v=b[i:i+l]; i+=l; out.append((f,w,v))
            elif w==1: v=b[i:i+8]; i+=8; out.append((f,w,v))
            elif w==5: v=b[i:i+4]; i+=4; out.append((f,w,v))
            else: break
        except Exception as e: break
    return out
for fn in sys.argv[1:]:
    b=open(fn,'rb').read(); print('==',fn,len(b))
    for f,w,v in parse(b):
        if w==2:
            print(f' f{f} len={len(v)} {v[:24].hex()} ascii={v[:40]!r}' if len(v)>40 else f' f{f} len={len(v)} {v.hex()}')
            if len(v)>60 and f in (2,8,10):
                for ff,ww,vv in parse(v):
                    if ww==2: print('    .',ff,len(vv),vv[:24].hex(), (repr(vv[:40]) if all(32<=c<127 for c in vv[:20]) else ''))
                    else: print('    .',ff,vv if isinstance(vv,int) else vv.hex())
        else: print(f' f{f} w{w} {v if isinstance(v,int) else v.hex()}')
