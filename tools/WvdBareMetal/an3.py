d=open('qok_v2.bin','rb').read()
def vint(q):
    r=0;s=0
    while True:
        c=d[q];q+=1;r|=(c&127)<<s
        if c<128:return r,q
        s+=7
def walk(q,end,ind=''):
    while q<end:
        a=q; f,q=vint(q); ff=f>>3; w=f&7
        if w==0:
            v,q=vint(q); print(ind,hex(a),'f',ff,'v',v)
        elif w==2:
            l,q=vint(q); print(ind,hex(a),'f',ff,'len',l, d[q:q+24].hex())
            if ff==2 and l<400: walk(q,q+l,ind+'  ')
            q+=l
        else: print(ind,'bad',hex(a),ff,w); break
i=d.find(bytes.fromhex('de1356bf9bf9db78'))-6
walk(i, i+1200)
