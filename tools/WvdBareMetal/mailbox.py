#!/usr/bin/env python3
"""Host-side mailbox for the bare-metal Widevine CDM run (multi-round).

Reads the latest CHALLENGE_HEX from bochs.log (E9 stream) after each
'waiting for license mailbox' marker; POSTs it to https://proxy.widevine.com/proxy
(application/octet-stream); writes the response into hd.img at LBA 50000:

   "WVMBOX01" (8) | uint32 len | uint32 seq | payload ...

The guest polls LBA 50000 (seq != last) and calls UpdateSession.
Loops until no new challenge appears (rounds: 0804 -> service cert -> license).
"""
import os, re, struct, sys, time, urllib.request, urllib.error

BASE = os.path.dirname(os.path.abspath(__file__))
LOG = os.path.join(BASE, 'bochs.log')
IMG = os.path.join(BASE, 'hd.img')
LBA = 50000
MAGIC = b'WVMBOX01'
MARK = 'waiting for license mailbox'


def e9text():
    q = os.environ.get('WV_E9FILE')
    if q:
        try:
            with open(q, 'rb') as fq: return fq.read().decode('latin1')
        except OSError: return ''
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


def latest_challenge(s):
    if MARK not in s:
        return None
    i = s.rfind('CHALLENGE_HEX:')
    if i < 0:
        return None
    j = s.find('\n', i)
    if j < 0:
        return None
    hx = s[i + len('CHALLENGE_HEX:'):j].strip()
    if len(hx) < 4 or len(hx) % 2:
        return None
    try:
        return bytes.fromhex(hx)
    except ValueError:
        return None


def main():
    # clear any stale mailbox from a previous run
    try:
        with open(IMG, 'r+b') as f:
            f.seek(LBA * 512); f.write(b'\0' * 512); f.flush(); os.fsync(f.fileno())
    except OSError:
        pass
    s = wait_for(lambda s: s if MARK in s else None, 700)
    if not s:
        print('no challenge marker found'); return 1
    seen_wait = s.count(MARK)
    seq = 0
    for rnd in range(8):
        ch = latest_challenge(s)
        if ch is None:
            print('no challenge'); break
        print('round', rnd, 'challenge', len(ch), ch[:16].hex())
        open(os.path.join(BASE, 'challenge_r%d.bin' % rnd), 'wb').write(ch)
        req = urllib.request.Request('https://proxy.widevine.com/proxy', data=ch,
                                     headers={'Content-Type': 'application/octet-stream'})
        try:
            with urllib.request.urlopen(req, timeout=120) as r:
                body = r.read()
                print('  POST', getattr(r, 'status', 0), 'len', len(body), body[:16].hex())
        except urllib.error.HTTPError as e:
            print('  HTTPError', e.code, e.read()[:200]); break
        except Exception as e:
            print('  POST failed', repr(e)); break
        open(os.path.join(BASE, 'license_r%d.bin' % rnd), 'wb').write(body)
        seq += 1
        hdr = MAGIC + struct.pack('<II', len(body), seq)
        payload = hdr + body
        payload += b'\0' * ((512 - len(payload) % 512) % 512)
        with open(IMG, 'r+b') as f:
            f.seek(LBA * 512); f.write(b'\0' * 8 + payload[8:]); f.flush(); os.fsync(f.fileno())
            f.seek(LBA * 512); f.write(MAGIC); f.flush(); os.fsync(f.fileno())
        print('  mailbox seq', seq, 'written')
        res = wait_for(lambda s: s if s.count(MARK) > seen_wait else None, 300)
        s = e9text() if res is None else res
        if res is None:
            print('  no next challenge (timeout)'); break
        seen_wait = s.count(MARK)
    ss = e9text()
    print('done; log len', len(ss))
    for l in ss.split('\n'):
        if ('[host]' in l) or ('UpdateSession returned' in l) or ('after update' in l):
            print(l[:200])
    return 0


if __name__ == '__main__':
    sys.exit(main())
