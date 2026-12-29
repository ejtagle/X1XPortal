import ctypes, ctypes.wintypes as wt, sys
pid=int(sys.argv[1])
k=ctypes.WinDLL('kernel32', use_last_error=True); k.OpenProcess.restype=wt.HANDLE
h=k.OpenProcess(0x0410, False, pid)
k.ReadProcessMemory.argtypes=[wt.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p]
class MBI(ctypes.Structure):
    _fields_=[('BaseAddress', ctypes.c_void_p), ('AllocationBase', ctypes.c_void_p), ('AllocationProtect', wt.DWORD), ('PartitionId', wt.WORD), ('RegionSize', ctypes.c_size_t), ('State', wt.DWORD), ('Protect', wt.DWORD), ('Type', wt.DWORD)]
k.VirtualQueryEx.argtypes=[wt.HANDLE, ctypes.c_void_p, ctypes.POINTER(MBI), ctypes.c_size_t]; k.VirtualQueryEx.restype=ctypes.c_size_t
def rd(a,n):
    b=ctypes.create_string_buffer(n); g=ctypes.c_size_t(0)
    if k.ReadProcessMemory(h, ctypes.c_void_p(a), b, n, ctypes.byref(g)): return b.raw[:g.value]
    return b''
pat=bytes.fromhex('de1356bf9bf9db78'); buf=ctypes.create_string_buffer(1<<20); addr=0; hits=[]
while addr<0x7fffffffffff:
    m=MBI(); r=k.VirtualQueryEx(h,ctypes.c_void_p(addr),ctypes.byref(m),ctypes.sizeof(m))
    if not r: break
    if m.State==0x1000 and (m.Protect&0xff) not in (0,1):
        off=0
        while off<m.RegionSize:
            n=min(1<<20,m.RegionSize-off); g=ctypes.c_size_t(0)
            if k.ReadProcessMemory(h,ctypes.c_void_p(m.BaseAddress+off),buf,n,ctypes.byref(g)):
                d=buf.raw[:g.value]; st=0
                while True:
                    i=d.find(pat,st)
                    if i<0: break
                    hits.append(m.BaseAddress+off+i); st=i+1
            off+=n
    addr=(m.BaseAddress or 0)+m.RegionSize
print('hits',[hex(x) for x in hits])
for x in hits[:2]:
    print('ctx',rd(x-16,16).hex(), rd(x+64,12).hex())

