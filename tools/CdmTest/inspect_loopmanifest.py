import re, os

s = open(os.path.join(os.environ['TEMP'], 'loop_manifest.mpd'), encoding='utf-8').read()
print('len', len(s), 'Periods', s.count('<Period'), 'AS', s.count('<AdaptationSet'), '/t/ count', s.count('/t/'))
for m in re.finditer(r'<AdaptationSet[^>]*>', s):
    print(m.group()[:220])
print('SegmentTemplates', s.count('<SegmentTemplate'))
print('inits', re.findall(r'initialization="([^"]+)"', s)[:12])
print('media', re.findall(r'media="([^"]+)"', s)[:12])
