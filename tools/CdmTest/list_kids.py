import re

s = open(r'G:\workspace\X1XPortal\tools\CdmTest\bin\Release\net8.0\cdm_dump\manifest.mpd', encoding='utf-8').read()
ps = re.findall(r'<Period[^>]*>.*?</Period>', s, re.S)[3]
for m in re.finditer(r'<AdaptationSet[^>]*>.*?</AdaptationSet>', ps, re.S):
    t = m.group(0)
    kids = set(re.findall(r'default_KID="([^"]+)"', t))
    idm = re.search(r'id="(\d+)"', t[:300])
    kind = 'video' if 'video/mp4' in t[:200] else ('audio' if 'audio/mp4' in t[:200] else 'other')
    print('AS', idm.group(1) if idm else '?', kind, kids)
