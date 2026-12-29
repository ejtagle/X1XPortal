import re,collections
o=open('e9_qemu.bin','rb').read().decode('latin1')
c=collections.Counter(re.findall(r'<([A-Za-z0-9_@?]+)>',o))
print(len(c)); print(' '.join('%s:%d'%(k,v) for k,v in sorted(c.items())))
