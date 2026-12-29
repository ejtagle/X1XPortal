import socket, time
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
def wait_pkt(secs):
    t0=time.time()
    while time.time()-t0<secs:
        p=recv_pkt()
        if p: return p
    return None
send(b'qSupported:multiprocess+;swbreak+;hwbreak+;vContSupported+'); wait_pkt(3)
send(b'?'); print('state',wait_pkt(3))
send(b'Z4,0x1f900200,0x220'); print('Z4',wait_pkt(3))
send(b'c')
print('sent c; waiting...')
p=wait_pkt(90)
print('pause pkt',p[:120] if p else None)
if p and p[:1] in (b'T',b'S'):
    send(b'g'); r=wait_pkt(5)
    hx=r.decode(); print('g len',len(hx))
    rip=int(hx[16*16:17*16],16); rsp=int(hx[7*16:8*16],16)
    print('rip',hex(rip),'rsp',hex(rsp))
    send('m%x,40'%rsp); m=wait_pkt(5); print('stk',m)
