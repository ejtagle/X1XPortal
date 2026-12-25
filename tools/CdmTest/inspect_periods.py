import re

s = open(r'G:\workspace\X1XPortal\tools\CdmTest\bin\Release\net8.0\cdm_dump\manifest.mpd', encoding='utf-8').read()
periods = re.findall(r'<Period[^>]*>.*?</Period>', s, re.S)
for i, p in enumerate(periods):
    m = re.search(r'<AdaptationSet[^>]*id="(\d+)"[^>]*mimeType="video/mp4"[^>]*>.*?<SegmentTemplate[^>]*? initialization="([^"]+)"[^>]*>', p, re.S)
    if not m:
        # try other order of attrs
        m2 = re.search(r'<AdaptationSet[^>]*mimeType="video/mp4"[^>]*id="(\d+)"', p)
        st = re.search(r'<SegmentTemplate[^>]*>', p)
        sn = re.search(r'startNumber="(\d+)"', st.group(0)) if st else None
        print(i, 'video AS', m2.group(1) if m2 else None, 'startNumber', sn.group(1) if sn else None, 'template head', st.group(0)[:160] if st else None)
        tl = re.search(r'<SegmentTimeline>.*?</SegmentTimeline>', p, re.S)
        print('   timeline', tl.group(0)[:200] if tl else None)
        continue
    st = re.search(r'<SegmentTemplate[^>]*>', p).group(0)
    sn = re.search(r'startNumber="(\d+)"', st)
    print(i, 'video AS', m.group(1), 'startNumber', sn.group(1) if sn else None, 'init', m.group(2)[-40:])
    tl = re.search(r'<SegmentTimeline>.*?</SegmentTimeline>', p, re.S)
    print('   timeline', tl.group(0)[:200] if tl else None)
