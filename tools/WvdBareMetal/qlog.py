p='wvapi.c'; s=open(p,encoding='utf-8').read()
old="        const uint16_t *dn = (const uint16_t *)args[0];\n        if (!dn || (dn[0] | 0x20) != 'c' || dn[1] != ':') return 0;   /* only C: exists */"
assert old in s
new="        const uint16_t *dn = (const uint16_t *)args[0];\n        { static int qdn; if (qdn < 8) { kputs(\"QDDin:\"); for (int qi=0; qi<24 && dn && dn[qi]; qi++) kputc((char)dn[qi]); kputc(10); qdn++; } }\n        if (!dn || (dn[0] | 0x20) != 'c' || dn[1] != ':') return 0;   /* only C: exists */"
open(p,'w',encoding='utf-8',newline='').write(s.replace(old,new))
print('patched')
