import xml.etree.ElementTree as ET, os, re

p = os.path.join(os.environ['TEMP'], 'loop_manifest.mpd')
s = open(p, encoding='utf-8').read()
try:
    root = ET.fromstring(s)
    print('XML OK, root', root.tag)
except Exception as e:
    print('XML PARSE FAIL', e)
    print(s[:1000])
    raise SystemExit

ns = '{urn:mpeg:dash:schema:mpd:2011}'
for i, per in enumerate(root.findall(ns+'Period')[:8]):
    print(i, per.attrib, 'AS', len(per.findall(ns+'AdaptationSet')))
print('total periods', len(root.findall(ns+'Period')))
print('MPD attrs:', {k: v for k, v in root.attrib.items() if k != 'xmlns'})
print(s[:600])
