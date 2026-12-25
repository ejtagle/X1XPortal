import struct, os

p = os.path.join(os.environ['TEMP'], 'loop_aud2_init.mp4')
b = open(p, 'rb').read()
print('len', len(b))

def walk(o, end, depth):
    while o + 8 <= end:
        sz = struct.unpack_from('>I', b, o)[0]
        t = b[o+4:o+8].decode('latin1', 'replace')
        print('  ' * depth + t, sz, '@', o)
        if sz < 8:
            return
        if t in ('moov', 'trak', 'mdia', 'minf', 'stbl', 'dinf', 'edts'):
            walk(o + 8, o + sz, depth + 1)
        elif t == 'stsd':
            walk(o + 16, o + sz, depth + 1)
        elif t in ('mp4a', 'enca', 'avc1', 'encv'):
            # sample entry: 8 header + 78 bytes for video, 28 for audio
            skip = 28 if t in ('mp4a', 'enca') else 86
            walk(o + skip, o + sz, depth + 1)
        o += sz

walk(0, len(b), 0)
i = b.find(b'esds')
print('esds at', i)
if i > 0: print(b[i-4:i+40].hex())
i = b.find(b'sinf')
print('sinf at', i)
