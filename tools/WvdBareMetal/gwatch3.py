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
def waitp(secs):
    t0=time.time()
    while time.time()-t0<secs:
        p=recv_pkt()
        if p: return p
    return None
def reg(hx,i):
    return int.from_bytes(bytes.fromhex(hx[i*16:(i+1)*16]),'little')
for k in range(6000):
    send(b'c')
    p=waitp(120)
    if not p: print('timeout at',k); break
    if p[:1] not in (b'T',b'S'):
        print('pkt',p[:80]); continue
    send(b'g'); r=waitp(5)
    hx=r.decode(); rip=reg(hx,16); rsp=reg(hx,7)
    if k%50==0 or rip>=0x180000000: print(k,'stop',p[:70],'rip',hex(rip),'rsp',hex(rsp))
    if rip>=0x180000000:
        send('m%x,80'%rsp); print('stk',waitp(5))
        break
