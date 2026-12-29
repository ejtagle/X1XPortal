import socket,time
s=socket.create_connection(('127.0.0.1',12345),timeout=10); s.settimeout(1.0); buf=b''
def recv_pkt():
    global buf
    while True:
        i=buf.find(b'$')
        if i>=0:
            j=buf.find(b'#',i)
            if j>=0 and len(buf)>=j+3:
                p=buf[i+1:j]; buf=buf[j+3:]; s.sendall(b'+'); return p
        try:
            d=s.recv(65536)
            if not d: return b'EOF'
            buf+=d
        except socket.timeout: return None
def send(p):
    if isinstance(p,str): p=p.encode()
    s.sendall(b'$'+p+b'#'+('%02x'%(sum(p)&0xff)).encode())
def wait_for(prefixes, timeout):
    t0=time.time()
    while time.time()-t0<timeout:
        p=recv_pkt()
        if p is None: continue
        if any(p.startswith(x) for x in prefixes): return p
    return None
def reg(hx,i): return int.from_bytes(bytes.fromhex(hx[i*16:(i+1)*16]),'little')
send(b'qSupported:multiprocess+;swbreak+;hwbreak+;vContSupported+'); wait_for([b'PacketSize'],30)
send(b'?'); wait_for([b'T',b'S'],30)
# break at the GetFinalPathNameByHandleW caller return
send(b'Z0,0x1802aa8ab,1'); wait_for([b'OK',b'E'],30)
send(b'c')
p=wait_for([b'T',b'S'],120); print('hit',p[:60],flush=True)
# dump the string-table region and nearby globals
for addr in [0x1850d5940, 0x1850d5980, 0x1850d5a00, 0x1fda8]:
    send('m%x,256'%addr); m=recv_pkt()
    print('=== mem',hex(addr),flush=True)
    if m and not m.startswith(b'E'):
        b=bytes.fromhex(m.decode())
        for o in range(0,256,16):
            print('%04x'%o,b[o:o+16].hex(), ''.join(chr(c) if 32<=c<127 else '.' for c in b[o:o+16]),flush=True)
    else: print('read failed',m,flush=True)
