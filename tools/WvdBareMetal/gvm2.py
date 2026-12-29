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
send(b'qSupported:multiprocess+;swbreak+;hwbreak+;vContSupported+'); print('qsup',wait_for([b'PacketSize'],30),flush=True)
send(b'?'); print('st',wait_for([b'T',b'S'],30),flush=True)
send(b'Z0,0x1802aa8ab,1'); print('Z0',wait_for([b'OK',b'E'],30),flush=True)
send(b'c')
p=wait_for([b'T',b'S'],120); print('hit',p[:60],flush=True)
# remove the bp so stepping is clean, then single-step 40 times logging rip and key regs
send(b'z0,0x1802aa8ab,1'); wait_for([b'OK',b'E'],30)
seen={}
for i in range(60):
    send(b's')
    q=wait_for([b'T',b'S'],60)
    if not q: print('timeout at step',i); break
    send(b'g'); rr=None
    while rr is None: rr=recv_pkt()
    hx=rr.decode(); rip=reg(hx,16); rsp=reg(hx,7); rax=reg(hx,0); rcx=reg(hx,2); rdx=reg(hx,3); rsi=reg(hx,4); rdi=reg(hx,5)
    print(i,'rip',hex(rip),'rsp',hex(rsp),'rax',hex(rax),'rcx',hex(rcx),'rdx',hex(rdx),'rsi',hex(rsi),'rdi',hex(rdi),flush=True)
