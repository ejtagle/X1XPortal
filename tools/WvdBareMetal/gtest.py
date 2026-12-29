import socket, time, sys
HOST='127.0.0.1'; PORT=12345
s=socket.create_connection((HOST,PORT),timeout=10)
s.settimeout(2.0)
buf=b''
def recv_pkt():
    global buf
    while True:
        i=buf.find(b'$')
        if i>=0:
            j=buf.find(b'#',i)
            if j>=0 and len(buf)>=j+3:
                payload=buf[i+1:j]; c=buf[j+3:]
                buf=c
                # ack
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
    cs=sum(p)&0xff
    s.sendall(b'$'+p+b'#'+('%02x'%cs).encode())

send_pkt(b'qSupported:multiprocess+;swbreak+;hwbreak+;vContSupported+')
print('qsup', recv_pkt())
send_pkt(b'?')
print('?', recv_pkt())
send_pkt(b'g')
r=recv_pkt(); print('g len', len(r) if r else None, r[:64] if r else None)

