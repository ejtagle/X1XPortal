#!/usr/bin/env python3
# test_find_rsa.py — validate find_rsa_in_dump.py against synthetic RSA-1024 keys.
import os, sys, tempfile, subprocess
from Crypto.PublicKey import RSA

PY = sys.executable
DET = os.path.join(os.path.dirname(__file__), 'find_rsa_in_dump.py')

def run_detector(blob: bytes, raw=True):
    fd, path = tempfile.mkstemp(suffix='.bin'); os.close(fd)
    open(path, 'wb').write(blob)
    args = [PY, DET, path] + (['--raw'] if raw else [])
    r = subprocess.run(args, capture_output=True, text=True, timeout=120)
    os.unlink(path)
    return r.stdout + r.stderr

fails = 0
# Test 1: PKCS#1 DER RSA-1024 private key embedded in random padding
for trial in range(3):
    key = RSA.generate(1024)
    der = key.export_key('DER', pkcs=1)  # PKCS#1 RSAPrivateKey
    blob = os.urandom(8192) + der + os.urandom(8192)
    out = run_detector(blob)
    found = '[KEY]' in out and 'TOTAL valid RSA private keys found: 1' in out
    print(f"Test1.{trial} PKCS#1 DER embedded: {'PASS' if found else 'FAIL'}")
    if not found:
        fails += 1; print(out[:800])

# Test 2: key at offset 0 (no leading padding)
key = RSA.generate(1024)
der = key.export_key('DER', pkcs=1)
out = run_detector(der + os.urandom(4096))
found = '[KEY]' in out
print(f"Test2 DER at offset 0: {'PASS' if found else 'FAIL'}")
if not found: fails += 1; print(out[:800])

# Test 3: PKCS#8 wrapped (PrivateKeyInfo) — inner RSAPrivateKey should still be found
key = RSA.generate(1024)
p8 = key.export_key('DER', pkcs=8, protection=None)  # unencrypted PKCS#8
out = run_detector(os.urandom(4096) + p8 + os.urandom(4096))
found = '[KEY' in out
print(f"Test3 PKCS#8 wrapped: {'PASS' if found else 'FAIL'}")
if not found: fails += 1; print(out[:800])

# Test 4: negative — random data should yield 0 keys
out = run_detector(os.urandom(200000))
found = 'TOTAL valid RSA private keys found: 0' in out
print(f"Test4 random data (expect 0): {'PASS' if found else 'FAIL'}")
if not found: fails += 1; print(out[:500])

# Test 5: RSA-2048 DER (different modulus length) — should NOT match the 1024 anchor,
# but detector's loose/e-anchor may or may not catch it; just report.
key = RSA.generate(2048)
der = key.export_key('DER', pkcs=1)
out = run_detector(os.urandom(4096) + der + os.urandom(4096))
print(f"Test5 RSA-2048 DER: keys_found_line={[l for l in out.splitlines() if 'TOTAL' in l]}")

print("\n" + ("ALL DETECTOR TESTS PASSED" if fails == 0 else f"{fails} TEST(S) FAILED"))
sys.exit(1 if fails else 0)
