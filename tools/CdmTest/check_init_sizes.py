import struct, os

p = os.path.join(os.environ['TEMP'], 'loop_init.mp4')
b = open(p, 'rb').read()
print('len', len(b))

def walk(o, end, depth):
    while o + 8 <= end:
        sz = struct.unpack_from('>I', b, o)[0]
        t = b[o+4:o+8].decode('latin1', 'replace')
        flag = '' if o + sz <= end else '  <-- OVERRUN'
        print('  ' * depth + f'{t} {sz} @{o} end={o+sz}{flag}')
        if sz < 8:
            print('bad size'); return
        if t in ('moov', 'trak', 'mdia', 'minf', 'stbl', 'dinf', 'edts'):
            walk(o + 8, o + sz, depth + 1)
        elif t == 'stsd':
            walk(o + 16, o + sz, depth + 1)
        elif t in ('avc1', 'encv'):
            walk(o + 86, o + sz, depth + 1)
        o += sz

walk(0, len(b), 0)
