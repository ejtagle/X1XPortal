import re

s = open(r'G:\workspace\X1XPortal\tools\CdmTest\bin\Release\net8.0\cdm_dump\manifest.mpd', encoding='utf-8').read()
ps = re.findall(r'<Period[^>]*>.*?</Period>', s, re.S)
p = ps[3]
m = re.search(r'<AdaptationSet[^>]*id="401569895"[^>]*>.*?</AdaptationSet>', p, re.S)
b = m.group(0)
print('len', len(b))
for mm in re.finditer(r'<(/?)?([A-Za-z:]+)[^>]*>', b):
    print(mm.start(), mm.group()[:180].replace('\n', ' '))
