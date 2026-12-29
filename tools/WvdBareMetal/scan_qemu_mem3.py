import ctypes, ctypes.wintypes as wt, sys
k=ctypes.WinDLL('kernel32', use_last_error=True)
k.OpenProcess.restype=wt.HANDLE
k.ReadProcessMemory.restype=wt.BOOL
pid=20072
h=k.OpenProcess(0x0410, False, pid)
print('handle',h)
class MBI(ctypes.Structure):
    _fields_=[('BaseAddress', ctypes.c_void_p), ('AllocationBase', ctypes.c_void_p), ('AllocationProtect', wt.DWORD), ('PartitionId', wt.WORD), ('RegionSize', ctypes.c_size_t), ('State', wt.DWORD), ('Protect', wt.DWORD), ('Type', wt.DWORD)]
k.VirtualQueryEx.argtypes=[wt.HANDLE, ctypes.c_void_p, ctypes.POINTER(MBI), ctypes.c_size_t]
k.VirtualQueryEx.restype=ctypes.c_size_t
buf=ctypes.create_string_buffer(1<<20)
addr=0
pats={'exe':bytes.fromhex('de1356bf9bf9db7803093576db29fb29597d53c0790db59b9a6c7cdedccd01789d71ea245fa9ac3125bdce5aa0de0db054cfb623ec722b045507930f8ca8bc0f'),
 'cid':b'widevine_cdm_version','dll':bytes.fromhex('87a10f3c918340d3'),'wvcdm':bytes.fromhex('8b8e55347a7a496c'),'vmpstart':bytes.fromhex('0a890930820485')}
hits={k:[] for k in pats}
total=0; regs=0
while addr < 0x7fffffffffff:
    mbi=MBI()
    r=k.VirtualQueryEx(h, ctypes.c_void_p(addr), ctypes.byref(mbi), ctypes.sizeof(mbi))
    if not r: break
    base=mbi.BaseAddress or 0; size=mbi.RegionSize or 0
    if not size: break
    if mbi.State==0x1000 and (mbi.Protect & 0xff) not in (0,1):
        regs+=1; total+=size
        off=0
        while off<size:
            chunk=min(1<<20, size-off)
            n=ctypes.c_size_t(0)
            ok=k.ReadProcessMemory(h, ctypes.c_void_p(base+off), buf, chunk, ctypes.byref(n))
            if ok and n.value:
                data=buf.raw[:n.value]
                for name,p in pats.items():
                    st=0
                    while True:
                        i=data.find(p,st)
                        if i<0: break
                        hits[name].append(base+off+i); st=i+1
            off+=chunk
    addr=base+size
print('regions',regs,'bytes',total)
for name,v in hits.items(): print(name,len(v),[hex(x) for x in v[:20]])
