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
def rdmem(addr,n):
    send('m%x,%x'%(addr,n)); r=recv_pkt();
    if r is None: return b''
    if r.startswith(b'E'): return b''
    return bytes.fromhex(r.decode())
send(b'qSupported:multiprocess+;swbreak+;hwbreak+;vContSupported+'); print('qsup',wait_for([b'PacketSize'],30),flush=True)
send(b'?'); print('st',wait_for([b'T',b'S'],30),flush=True)
send(b'Z0,0x1b1f3,1'); print('Z0',wait_for([b'OK',b'E'],30),flush=True)
send(b'c'); print('continued',flush=True)
for hit in range(8):
    p=wait_for([b'T',b'S'],120)
    if not p: print('timeout hit',hit); break
    send(b'g'); r=None
    while r is None: r=recv_pkt()
    hx=r.decode()
    rsp=reg(hx,7); rip=reg(hx,16); rcx=reg(hx,2); rdx=reg(hx,3); r8=reg(hx,8); r9=reg(hx,9); rax=reg(hx,0)
    print('HIT',hit,p[:80],flush=True)
    print(' rax',hex(rax),'rcx',hex(rcx),'rdx',hex(rdx),'r8',hex(r8),'r9',hex(r9),'rsp',hex(rsp),'rip',hex(rip),flush=True)
    stk=rdmem(rsp,0x80); qs=[int.from_bytes(stk[i:i+8],'little') for i in range(0,len(stk)-7,8)]
    print(' stack',[hex(x) for x in qs],flush=True)
    send(b'c')
