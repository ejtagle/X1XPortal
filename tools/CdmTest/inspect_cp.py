import re

s = open(r'G:\workspace\X1XPortal\tools\CdmTest\bin\Release\net8.0\cdm_dump\manifest.mpd', encoding='utf-8').read()
ps = re.findall(r'<Period[^>]*>.*?</Period>', s, re.S)[3]
m = re.search(r'<AdaptationSet[^>]*id="401569895"[^>]*>.*?</AdaptationSet>', ps, re.S)
t = m.group(0)
i = t.find('<ContentProtection')
print(t[i:i+2000])
print('---')
print('has drm_label?', 'drm_label' in t, 'labels:', re.findall(r'label="([^"]+)"', t)[:20])
