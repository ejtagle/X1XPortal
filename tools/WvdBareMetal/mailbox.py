#!/usr/bin/env python3
"""Host-side mailbox for the bare-metal Widevine CDM run.

Reads CHALLENGE_HEX from bochs.log (E9 stream), POSTs it to
https://proxy.widevine.com/proxy (application/octet-stream), writes the
license response into hd.img at LBA 50000:

   "WVMBOX01" (8) | uint32 len | uint32 seq | payload ...

The guest polls LBA 50000 via ATA, then calls UpdateSession.
"""
import os, re, struct, sys, time, urllib.request, urllib.error

BASE = os.path.dirname(os.path.abspath(__file__))
LOG = os.path.join(BASE, 'bochs.log')
IMG = os.path.join(BASE, 'hd.img')
LBA = 50000
MAGIC = b'WVMBOX01'


def e9text():
    out = []
    try:
        with open(LOG, 'r', errors='ignore') as f:
            for line in f:
                m = re.search(r'8-bit write to 00e9 = ([0-9a-fA-F]{2})', line)
                if m:
                    out.append(chr(int(m.group(1), 16)))
    except OSError:
        pass
    return ''.join(out)


def wait_for(pred, timeout):
    t0 = time.time()
    while time.time() - t0 < timeout:
        s = e9text()
        r = pred(s)
        if r is not None:
            return r
        time.sleep(0.5)
    return None


def main():
    def find_challenge(s):
        if 'waiting for license mailbox' not in s:
            return None                  # challenge hex line not finished yet
        i = s.rfind('CHALLENGE_HEX:')
        if i < 0:
            return None
        line = s[i:].split('\n', 1)[0]
        hx = line[len('CHALLENGE_HEX:'):].strip()
        if len(hx) > 200 and len(hx) % 2 == 0:
            try:
                return bytes.fromhex(hx)
            except ValueError:
                return None
        return None

    challenge = wait_for(find_challenge, 700)
    if not challenge:
        print('no challenge found'); return 1
    print('challenge', len(challenge), challenge[:16].hex())
    open(os.path.join(BASE, 'challenge_r89.bin'), 'wb').write(challenge)

    req = urllib.request.Request('https://proxy.widevine.com/proxy', data=challenge,
                                 headers={'Content-Type': 'application/octet-stream'})
    try:
        with urllib.request.urlopen(req, timeout=120) as r:
            body = r.read()
            print('POST status', getattr(r, 'status', 0), 'len', len(body), body[:32].hex())
            print('headers:', dict(r.headers))
    except urllib.error.HTTPError as e:
        print('HTTPError', e.code, e.read()[:400]); return 2
    except Exception as e:
        print('POST failed', repr(e)); return 2

    open(os.path.join(BASE, 'license_r89.bin'), 'wb').write(body)

    hdr = MAGIC + struct.pack('<II', len(body), 1)
    payload = hdr + body
    pad = (512 - len(payload) % 512) % 512
    payload += b'\0' * pad

    with open(IMG, 'r+b') as f:
        f.seek(LBA * 512)
        f.write(b'\0' * 8 + payload[8:])       # content first, magic cleared
        f.flush(); os.fsync(f.fileno())
        f.seek(LBA * 512)
        f.write(MAGIC)                          # then magic
        f.flush(); os.fsync(f.fileno())
    print('mailbox written at LBA', LBA, 'total', 16 + len(body))

    # watch the guest pick it up
    r = wait_for(lambda s: ('UpdateSession returned' in s) or None, 180)
    s = e9text()
    print('log len', len(s))
    for l in s.split('\n'):
        if '[host]' in l or 'UpdateSession' in l or 'after update' in l or 'CHALLENGE' in l:
            print(l[:200])
    return 0


if __name__ == '__main__':
    sys.exit(main())
