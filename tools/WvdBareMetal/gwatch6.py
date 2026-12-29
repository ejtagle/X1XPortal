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
        # ignore stray
    return None
def reg(hx,i): return int.from_bytes(bytes.fromhex(hx[i*16:(i+1)*16]),'little')
send(b'qSupported:multiprocess+;swbreak+;hwbreak+;vContSupported+')
print('qsup', wait_for([b'PacketSize'],30), flush=True)
send(b'?'); print('st', wait_for([b'T',b'S'],30), flush=True)
send(b'Z4,0x1f900200,0x220'); print('Z4', wait_for([b'OK',b'E'],30), flush=True)
send(b'c'); print('cont sent', flush=True)
t0=time.time(); k=0
while time.time()-t0<900:
    p=recv_pkt()
    if p is None: continue
    k+=1
    if not (p.startswith(b'T') or p.startswith(b'S')):
        print('other',p[:80],flush=True); continue
    send(b'g'); r=None
    while r is None: r=recv_pkt()
    hx=r.decode(); rip=reg(hx,16); rsp=reg(hx,7)
    print('HIT',k,'rip',hex(rip),'rsp',hex(rsp),'t',round(time.time()-t0,1),flush=True)
    if rip>=0x180000000:
        send('m%x,100'%rsp); print('stk', recv_pkt(), flush=True)
        break
    send(b'c')
