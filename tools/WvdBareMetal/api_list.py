import re,collections
o=open('e9_qemu.bin','rb').read().decode('latin1')
c=collections.Counter(re.findall(r'<([A-Za-z0-9_]+)>',o))
names=[k for k in c if any(x in k.lower() for x in ['path','file','module','name','handle','full','query'])]
for k in sorted(names): print(k,c[k])
