#!/usr/bin/env python3
# capture_key.py — wait for the bare-metal CDM to reach the post-signing mailbox-wait
# pause, then stop the VM and dump all guest physical RAM via the QEMU monitor.
#   python capture_key.py [e9file] [outfile]
import socket, time, os, sys

E9   = sys.argv[1] if len(sys.argv) > 1 else 'e9_qemu.bin'
OUT  = sys.argv[2] if len(sys.argv) > 2 else 'G:/workspace/X1XPortal/tools/WvdBareMetal/memdump.bin'
MARK = b'waiting for license mailbox'
MON  = ('127.0.0.1', 4444)

def e9():
    try: return open(E9, 'rb').read()
    except OSError: return b''

# 1) wait for the pause marker (kernel spins in the mailbox loop after signing)
t0 = time.time(); reached = False
while time.time() - t0 < 2400:
    if MARK in e9():
        reached = True; break
    time.sleep(5)
if not reached:
    print('TIMEOUT waiting for pause marker'); sys.exit(1)
print(f'pause marker reached at +{time.time()-t0:.0f}s', flush=True)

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
