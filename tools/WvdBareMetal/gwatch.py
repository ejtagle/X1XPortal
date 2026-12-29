import socket, sys, time
PORT=12345
s=socket.create_connection(('127.0.0.1',PORT),timeout=10)
s.settimeout(5.0)
buf=b''
def recv_pkt():
    global buf
    while True:
        i=buf.find(b'$')
        if i>=0:
            j=buf.find(b'#',i)
            if j>=0 and len(buf)>=j+3:
                payload=buf[i+1:j]
                buf=buf[j+3:]
                s.sendall(b'+')
                return payload
        try:
            d=s.recv(65536)
            if not d: return None
            buf+=d
        except socket.timeout:
            return None
def send_pkt(p):
    if isinstance(p,str): p=p.encode()
    s.sendall(b'$'+p+b'#'+('%02x'%(sum(p)&0xff)).encode())
send_pkt(b'qSupported:multiprocess+;swbreak+;hwbreak+;vContSupported+'); recv_pkt()
send_pkt(b'?'); recv_pkt()
# access watchpoint on wide path strings (0x1F900200..) length 0x220
send_pkt(b'Z4,0x1f900200,0x220'); print('Z4 ->', recv_pkt())
send_pkt(b'vCont;c')
hits=0
while True:
    p=recv_pkt()
    if p is None:
        print('timeout/no pkt'); break
    if p[:1] in (b'T', b'S'):
        hits+=1
        send_pkt(b'g'); r=recv_pkt()
        hx=r.decode(); rip=int(hx[16*16:17*16],16); rsp=int(hx[7*16:8*16],16)
        print('hit',hits,'stop',p[:60],'rip',hex(rip),'rsp',hex(rsp))
        if rip>=0x180000000:
            # dump stack qwords
            send_pkt('m%x,40'%rsp); m=recv_pkt(); print('stack', m[:160] if m else None)
            break
        send_pkt(b'vCont;c')
    else:
        print('other pkt', p[:80])
