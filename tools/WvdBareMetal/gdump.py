import socket
s=socket.create_connection(('127.0.0.1',12345),timeout=10); s.settimeout(2.0); buf=b''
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
    s.sendall(b'$'+p+b'#'+('%02x'%(sum(p)&0xff)).encode())
send(b'g'); r=recv_pkt(); hx=r.decode(); print('len',len(hx))
chunks=[hx[i:i+16] for i in range(0,len(hx),16)]
for i,c in enumerate(chunks[:28]): print(i,c,int(c,16) if len(c)==16 else c)
