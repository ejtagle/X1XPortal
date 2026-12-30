#!/usr/bin/env python3
# capture_key.py — wait for the bare-metal CDM to reach the post-signing mailbox-wait
# pause, then stop the VM and dump all guest physical RAM via the QEMU monitor.
#   python capture_key.py [e9file] [outfile]
import socket, time, os, sys, re

E9   = sys.argv[1] if len(sys.argv) > 1 else 'e9_qemu.bin'
OUT  = sys.argv[2] if len(sys.argv) > 2 else 'G:/workspace/X1XPortal/tools/WvdBareMetal/memdump.bin'
MON  = ('127.0.0.1', 4444)
# Trigger on the PRIVACY challenge (the device-key-signed LicenseRequest, ~4268 B),
# NOT the first 2-byte 0804 service-cert request. hex run >= 4000 chars => >=2000 B.
MIN_HEX = 4000

def e9():
    try: return open(E9, 'rb').read()
    except OSError: return b''

def big_challenge(o):
    for m in re.finditer(rb'CHALLENGE_HEX:([0-9a-fA-F]+)', o):
        if len(m.group(1)) >= MIN_HEX:
            return len(m.group(1)) // 2
    return 0

# 1) wait for the privacy challenge to be emitted (signing just completed)
t0 = time.time(); reached = False; sz = 0
while time.time() - t0 < 2400:
    sz = big_challenge(e9())
    if sz:
        reached = True; break
    time.sleep(2)
if not reached:
    print('TIMEOUT waiting for privacy challenge'); sys.exit(1)
print(f'privacy challenge ({sz} B) detected at +{time.time()-t0:.0f}s', flush=True)

# 2) connect to the QEMU monitor, stop the CPU for a consistent snapshot
s = socket.create_connection(MON, timeout=10); s.settimeout(0.5)
def drain(t):
    end = time.time() + t
    while time.time() < end:
        try:
            if not s.recv(65536): break
        except socket.timeout: pass
drain(1.0)
s.sendall(b'stop\n'); drain(2.0)
print('VM stop sent', flush=True)

# 3) dump all guest physical memory
if os.path.exists(OUT.replace('/', os.sep)):
    os.remove(OUT.replace('/', os.sep))
s.sendall(('dump-guest-memory ' + OUT + '\n').encode())
print(f'dump-guest-memory -> {OUT} sent; waiting for file...', flush=True)

# 4) poll the filesystem until the dump file exists and its size stabilises
path = OUT.replace('/', os.sep)
last = -1; stable = 0; t0 = time.time()
while time.time() - t0 < 600:
    try: sz = os.path.getsize(path)
    except OSError: sz = 0
    if sz > 0 and sz == last:
        stable += 1
        if stable >= 3:
            print(f'dump complete: {sz} bytes ({sz/1048576:.1f} MB) at {path}', flush=True)
            break
    else:
        stable = 0
    last = sz; time.sleep(2)
else:
    print(f'dump may be incomplete: last size {last}', flush=True)

try: s.sendall(b'cont\n')
except OSError: pass
s.close()
