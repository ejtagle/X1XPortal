#!/usr/bin/env python3
# bm_capture.py — launch bare-metal QEMU (widevinecdm.dll) with gdbstub, arm hardware breakpoints at
# the AES kernel entries, and log rip+regs+memory at each hit (in-flight key-unwrap capture).
# Usage: python bm_capture.py [gdb_port] [logpath] [minutes]
import subprocess, socket, time, sys, os
sys.path.insert(0, r'G:\workspace\X1XPortal\tools\WvdExtract')
from gdbstub_client import Rsp

QEMU = os.path.expandvars(r'%TEMP%\qemu\qemu-system-x86_64.exe')
BM   = r'G:\workspace\X1XPortal\tools\WvdBareMetal'
PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 12347
LOG  = sys.argv[2] if len(sys.argv) > 2 else os.path.join(BM, 'bm_capture.log')
MINS = float(sys.argv[3]) if len(sys.argv) > 3 else 25.0
BASE = 0x180000000                      # bare-metal DLL load base (verified earlier)
AES_ENTRIES = [0x157e0, 0x15850, 0x15b40, 0x15d50]   # AES kernel entries (dec/enc/gcm variants)

cmd = [QEMU, '-accel','tcg','-m','512','-cpu','max','-boot','a',
       '-drive', f'file={BM}\\floppy.img,format=raw,index=0,media=floppy',
       '-drive', f'file={BM}\\hd.img,format=raw,index=1,media=disk',
       '-display','none','-no-reboot',
       '-monitor','telnet:127.0.0.1:4444',
       '-gdb', f'tcp::123{PORT-12300 if PORT<12400 else 99}']
# keep gdb port explicit to avoid arithmetic confusion:
cmd[-1] = f'tcp::{PORT}'

log = open(LOG, 'w')
def L(s):
    log.write(s + '\n'); log.flush(); print(s, flush=True)

L(f'launching QEMU gdb={PORT} monitor=4444 ...')
proc = subprocess.Popen(cmd, cwd=BM, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
# wait for gdbstub to accept connections
c = None
t0 = time.time()
while time.time() - t0 < 30:
    try:
        c = Rsp(port=PORT, timeout=5); break
    except Exception:
        time.sleep(1)
if c is None:
    L('FATAL: gdbstub not reachable'); proc.kill(); sys.exit(1)
L('gdbstub connected; arming AES-entry hardware breakpoints')
for e in AES_ENTRIES:
    try: c.hbreak(BASE + e)
    except Exception as ex: L(f'  hbreak {BASE+e:#x} failed: {ex}')
L('armed; capturing stops (raw regs hex + mem windows) ...')

t0 = time.time(); hits = 0
while time.time() - t0 < MINS * 60 and hits < 400:
    try:
        c.cont()
        r = c.send('g')                      # raw reg hex packet
        words = [r[i:i+16] for i in range(0, len(r), 16)]
        L(f'HIT#{hits} t={time.time()-t0:.0f}s nregs={len(words)} rip~{words[16] if len(words)>16 else "?"}')
        # dump first 20 regs raw + a mem window around likely ptr regs (raw hex words)
        L('  regs: ' + ' '.join(words[:20]))
        for wi in (2,3,4,5,8):               # candidate arg reg slots (rcx,rdx,rsi,rdi,r8)
            try:
                p = int(words[wi], 16)
                if 0x1000 < p < 0x7fffffffffff:
                    m = c.read_mem(p, 48)
                    L(f'   w{wi}({p:#x}): {m.hex()}')
            except Exception:
                pass
        hits += 1
    except Exception as ex:
        L(f'capture loop err: {ex}'); break
L(f'done hits={hits}')
try: proc.kill()
except Exception: pass
log.close()
