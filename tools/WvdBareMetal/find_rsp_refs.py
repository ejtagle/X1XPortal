import re
path = r"C:\Users\ejtagle\AppData\Local\Temp\wvd_dis.txt"
lo, hi = 0x180226e30, 0x18022d27b
out = []
for l in open(path, encoding="utf-16", errors="ignore"):
    m = re.match(r"^([0-9a-f]+):", l)
    if m:
        a = int(m.group(1), 16)
        if lo <= a < hi and "0x12c(%rsp)" in l:
            out.append(l.rstrip()[:160])
print(len(out))
for x in out[:60]:
    print(x)
