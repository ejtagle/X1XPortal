exec(open('parse_bm.py').read().split('for fn in')[0])
b=open('license_r1.bin','rb').read()
for f,w,v in parse(b):
  if f==2:
    for ff,ww,vv in parse(v):
      if ff==10: print('field10 =',vv)
      if ff in (7,10,14): print('  f',ff, ww, vv if isinstance(vv,int) else len(vv))
