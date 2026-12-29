import sys
exec(open('parse_bm.py').read().split('for fn in')[0])
b=open('challenge_r1.bin','rb').read()
top=parse(b)
f2=dict((f,v) for f,w,v in top if w==2 and f==2)  # wrong duplicate but ok
p=parse([v for f,w,v in top if f==2][0])
for f,w,v in p:
    if f in (2,3,8) and w==2:
        print('f',f,len(v))
        for ff,ww,vv in parse(v):
            if ww==2: print('  ',ff,len(vv),vv[:32].hex(),repr(vv[:60]) if ff in (1,2) else '')
            else: print('  ',ff,ww,vv)
