#!/usr/bin/env python3
# scan_strings.py — mine widevinecdm.dll for meaningful plaintext strings (crypto/key/provision landmarks).
import re, sys, struct
path = sys.argv[1] if len(sys.argv) > 1 else r'C:\Program Files\Google\Chrome\Application\159.0.8154.113\WidevineCdm\_platform_specific\win_x64\widevinecdm.dll'
d = open(path, 'rb').read()
kw = [b'key', b'rsa', b'aes', b'sha', b'crypt', b'provision', b'widevine', b'provider', b'cert',
      b'sign', b'oem', b'wvcdm', b'decrypt', b'encrypt', b'private', b'public', b'montgomery',
      b'gcm', b'cbc', b'pss', b'pkcs', b'wrap', b'unwr', b'store', b'secret', b'token', b'client',
      b'device', b'license', b'init', b'hash', b' hmac', b'HMAC', b'RSA', b'AES', b'SHA']
seen = set()
out = []
for m in re.finditer(rb'[\x20-\x7e]{5,}', d):
    s = m.group()
    low = s.lower()
    if any(k.lower() in low for k in kw):
        t = s.decode('latin1')
        # skip pure-noise / symbol runs
        if len(set(t)) <= 3:
            continue
        if t not in seen:
            seen.add(t)
            out.append((m.start(), t))
print(f'matching unique strings: {len(out)}')
for off, t in out[:120]:
    print(f'0x{off:07x}  {t[:110]}')
