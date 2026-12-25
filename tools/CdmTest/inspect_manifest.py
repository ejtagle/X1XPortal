import re

s = open(r'G:\workspace\X1XPortal\tools\CdmTest\bin\Release\net8.0\cdm_dump\manifest.mpd', encoding='utf-8').read()
ps = re.findall(r'<Period[^>]*>.*?</Period>', s, re.S)
p = ps[3]
print(p[:800])
print('--- AdaptationSets ---')
for m in re.finditer(r'<AdaptationSet[^>]*>', p):
    print('AS:', m.group()[:250])

m = re.search(r'<AdaptationSet[^>]*mimeType="video/mp4"[^>]*>(.*?)</AdaptationSet>', p, re.S)
body = m.group(1)
print('video AS body len', len(body))
print(body[:1500])
print('--- reps ---')
for rm in re.finditer(r'<Representation[^>]*>', body):
    print('  ', rm.group()[:400])
st = re.search(r'<SegmentTemplate[^>]*>', body)
print('ST:', st.group() if st else None)
