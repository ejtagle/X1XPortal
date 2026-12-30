#!/usr/bin/env python3
# gdbstub_client.py — minimal QEMU gdbstub (RSP) client: hardware breakpoints, reg/mem reads, capture loop.
import socket, sys, time

class Rsp:
    def __init__(self, host='127.0.0.1', port=12346, timeout=10):
        self.s = socket.create_connection((host, port), timeout=timeout)
        self.s.settimeout(timeout)
        self.buf = b''
    def _cksum(self, payload):
        return ('%02x' % (sum(payload) & 0xff)).encode()
    def _recv_until_dollar(self):
        # consume acks/+/- until a '$' packet begins; return payload bytes
        while True:
            b = self.s.recv(1)
            if not b: raise EOFError('closed')
            if b == b'+': continue
            if b == b'-': continue
            if b == b'$': break
            # ignore stray chars
        data = b''
        while True:
            c = self.s.recv(1)
            if not c: raise EOFError('closed')
            if c == b'#': break
            data += c
        self.s.recv(2)  # checksum
        self.s.sendall(b'+')
        return data
    def send(self, cmd):
        payload = cmd.encode() if isinstance(cmd, str) else cmd
        self.s.sendall(b'$' + payload + b'#' + self._cksum(payload))
        time.sleep(0.02)
        # drain any ack then read reply packet (stop reply or result)
        return self._recv_until_dollar()
    def interrupt(self):
        try: self.s.sendall(b'\x03')
        except Exception: pass
    # --- high-level ---
    def regs(self):
        r = self.send('g')
        return [int(r[i:i+16], 16) for i in range(0, len(r), 16)]
    def read_mem(self, addr, n):
        r = self.send('m%x,%x' % (addr, n))
        return bytes.fromhex(r.decode())
    def hbreak(self, addr):
        return self.send('Z0,%x,1' % addr)   # type0=exec, kind1
    def tbreak(self, addr):
        return self.send('Z1,%x,1' % addr)
    def remove_hbreak(self, addr):
        return self.send('z0,%x,1' % addr)
    def cont(self):
        return self.send('c')
    def step(self):
        return self.send('s')

def rip_of(regs):  # x86-64 gdb register order: rax,rbx,rcx,rdx,rsi,rdi,rbp,rsp,r8..r15,rip? (g returns in gdb order)
    return regs[16] if len(regs) > 16 else None

def main():
    mode = sys.argv[1] if len(sys.argv) > 1 else 'test'
    port = int(sys.argv[2]) if len(sys.argv) > 2 else 12346
    c = Rsp(port=port)
    print('connected')
    if mode == 'test':
        r = c.regs()
        print('regs[0:4]=', [hex(x) for x in r[:4]], 'len', len(r))
        c.hbreak(0x180000000 + 0x15850)
        print('hbreak set')
        c.remove_hbreak(0x180000000 + 0x15850)
        print('OK')
    elif mode == 'capture':
        base = int(sys.argv[3], 0) if len(sys.argv) > 3 else 0x180000000
        entries = [int(x, 0) for x in (sys.argv[4].split(',') if len(sys.argv) > 4 else ['0x157e0','0x15850','0x15b40','0x15d50'])]
        out = open(sys.argv[5] if len(sys.argv) > 5 else 'gdb_capture.log', 'w')
        for e in entries: c.hbreak(base + e)
        print('armed', [hex(base+e) for e in entries])
        t0 = time.time()
        hits = 0
        while time.time() - t0 < 600 and hits < 200:
            c.cont()
            # wait for stop reply: cont returns the packet; if it's a stop reply we parse regs
            try:
                r = c.regs()
            except Exception as ex:
                print('regs err', ex); break
            rip = r[16] if len(r) > 16 else 0
            rcx, rdx, r8, rsi, rdi = (r[2], r[3], r[10], r[5], r[4]) if len(r) > 10 else (0,0,0,0,0)
            line = f'HIT rip={rip:#x} rcx={rcx:#x} rdx={rdx:#x} rsi={rsi:#x} rdi={rdi:#x} r8={r8:#x}\n'
            out.write(line); out.flush()
            # dump a bit of memory at pointer-ish regs
            for name, p in (('rcx',rcx),('rsi',rsi),('rdi',rdi),('r8',r8)):
                if 0x1000 < p < 0x7fffffffffff:
                    try:
                        m = c.read_mem(p, 64)
                        out.write(f'   {name}->{p:#x}: {m.hex()}\n')
                    except Exception: pass
            out.flush()
            hits += 1
        print('capture done, hits=', hits)
        out.close()

if __name__ == '__main__':
    main()
