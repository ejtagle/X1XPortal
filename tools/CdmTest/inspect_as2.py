import re

s = open(r'G:\workspace\X1XPortal\tools\CdmTest\bin\Release\net8.0\cdm_dump\manifest.mpd', encoding='utf-8').read()
ps = re.findall(r'<Period[^>]*>.*?</Period>', s, re.S)[3]
for asid in ('401569895', '71027526'):
    m = re.search(r'<AdaptationSet[^>]*id="' + asid + r'"[^>]*>.*?</AdaptationSet>', ps, re.S)
    t = m.group(0)
    print('=== AS', asid, 'len', len(t))
    print(t[:400])
    for rm in re.finditer(r'<Representation[^>]*>', t):
        print('   ', rm.group()[:300])
    st = re.search(r'<SegmentTemplate[^>]*>', t)
    print('  ST:', st.group()[:400] if st else None)
