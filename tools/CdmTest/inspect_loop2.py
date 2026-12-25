import re, os

s = open(os.path.join(os.environ['TEMP'], 'loop_manifest.mpd'), encoding='utf-8').read()
print('Representation count', s.count('<Representation'))
print('non-/t/ inits:', [x for x in re.findall(r'initialization="([^"]+)"', s) if not x.startswith('/t/')][:5])
print('non-/t/ media:', [x for x in re.findall(r'media="([^"]+)"', s) if not x.startswith('/t/')][:5])
for m in re.finditer(r'<AdaptationSet[^>]*id="([0-9]+)"[^>]*>', s):
    pass
print('video AS count', s.count('mimeType="video/mp4"'))
print('number of Representations per AS', re.findall(r'<AdaptationSet[^>]*>', s)[0:3])
