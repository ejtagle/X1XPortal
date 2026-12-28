#!/usr/bin/env python3
"""Build synthetic PE32+ images that only carry the real export name table of
ntdll.dll / kernel32.dll.  Every exported name gets a 32-byte stub:
        mov eax, <id>        ; B8 id
        mov r11, <imm64>     ; 49 BB target   (kernel patches target + id)
        jmp r11              ; 41 FF E3
so a hash-based export lookup finds the name and calling it lands in our
wv_ext_common dispatcher (which logs the name and returns 0).
"""
import struct, sys

SYSTEM = r"C:\Windows\System32"

def get_exports(path):
    d = open(path, "rb").read()
    pe = struct.unpack_from("<I", d, 0x3C)[0]
    opt = pe + 24
    nsec = struct.unpack_from("<H", d, pe + 6)[0]
    so = struct.unpack_from("<H", d, pe + 20)[0]
    sec = opt + so
    secs = []
    for i in range(nsec):
        o = sec + 40 * i
        vsz, va, rawsz, raw = struct.unpack_from("<IIII", d, o + 8)
        secs.append((va, vsz, raw, rawsz))
    def r2o(rva):
        for va, vsz, raw, rawsz in secs:
            if va <= rva < va + vsz:
                return raw + (rva - va)
        return None
    er = struct.unpack_from("<I", d, opt + 112)[0]
    eo = r2o(er)
    nn = struct.unpack_from("<I", d, eo + 24)[0]
    aon = struct.unpack_from("<I", d, eo + 32)[0]
    names = []
    for i in range(nn):
        nr = struct.unpack_from("<I", d, r2o(aon) + 4 * i)[0]
        nm = d[r2o(nr):].split(b"\0")[0].decode("ascii", "ignore")
        if nm:
            names.append(nm)
    return sorted(set(names))

def build(names, dllname, imagebase):
    N = len(names)
    buf = bytearray(0x400)
    off = 0x1000
    exp = off; off += 40
    off = (off + 7) & ~7
    aof = off; off += 4 * N
    aon = off; off += 4 * N
    aono = off; off += 2 * N
    strs = bytearray()
    name_offs = []
    for nm in names:
        name_offs.append(off + len(strs))
        strs += nm.encode() + b"\0"
    off += len(strs)
    off = (off + 15) & ~15
    stub_off = off
    total = (stub_off + 32 * N + 0xFFF) & ~0xFFF

    buf = bytearray(total)
    buf[0:2] = b"MZ"
    struct.pack_into("<I", buf, 0x3C, 0x80)
    buf[0x80:0x84] = b"PE\0\0"
    # COFF file header (20 bytes at 0x84)
    struct.pack_into("<HHIIIHH", buf, 0x84, 0x8664, 1, 0, 0, 0, 0xF0, 0x2022)
    opt = 0x98
    struct.pack_into("<H", buf, opt, 0x20B)
    struct.pack_into("<I", buf, opt + 16, 0)             # AddressOfEntryPoint
    struct.pack_into("<Q", buf, opt + 24, imagebase)     # ImageBase
    struct.pack_into("<I", buf, opt + 32, 0x1000)        # SectionAlignment
    struct.pack_into("<I", buf, opt + 36, 0x200)         # FileAlignment
    struct.pack_into("<HH", buf, opt + 40, 6, 0)         # OS version
    struct.pack_into("<I", buf, opt + 56, total)         # SizeOfImage
    struct.pack_into("<I", buf, opt + 60, 0x400)         # SizeOfHeaders
    struct.pack_into("<I", buf, opt + 64, 0)             # CheckSum
    struct.pack_into("<H", buf, opt + 68, 3)             # Subsystem
    struct.pack_into("<H", buf, opt + 70, 0x160)         # DllCharacteristics
    struct.pack_into("<I", buf, opt + 108, 16)           # NumberOfRvaAndSizes
    struct.pack_into("<II", buf, opt + 112, exp, 40)     # export dir

    # one section header at opt+0xF0
    sh = opt + 0xF0
    buf[sh:sh+8] = b".text\0\0\0"
    struct.pack_into("<IIII", buf, sh + 8, total - 0x1000, 0x1000, total - 0x1000, 0x400)
    struct.pack_into("<I", buf, sh + 36, 0x60000020)

    # export directory
    name_rva = off
    dllname_b = dllname.encode() + b"\0"
    struct.pack_into("<IIHHIIIIIII", buf, exp, 0, 0, 0, 0, name_rva, 1, N, N, aof, aon, aono)
    # string area (after ordinal array)
    pos = 0x1000 + 40
    pos = (pos + 7) & ~7
    pos += 4 * N + 4 * N + 2 * N
    buf[pos:pos + len(strs)] = strs
    pos += len(strs)
    buf[pos:pos + len(dllname_b)] = dllname_b

    for i in range(N):
        struct.pack_into("<I", buf, aof + 4 * i, stub_off + 32 * i)
        struct.pack_into("<I", buf, aon + 4 * i, name_offs[i])
        struct.pack_into("<H", buf, aono + 2 * i, i)
    for i in range(N):
        s = stub_off + 32 * i
        buf[s] = 0xB8
        struct.pack_into("<I", buf, s + 1, i)
        buf[s + 5] = 0x49; buf[s + 6] = 0xBB
        struct.pack_into("<Q", buf, s + 7, 0)
        buf[s + 15] = 0x41; buf[s + 16] = 0xFF; buf[s + 17] = 0xE3
    return bytes(buf), N, stub_off

if __name__ == "__main__":
    base = r"G:\workspace\X1XPortal\tools\WvdBareMetal"
    kn = get_exports(SYSTEM + r"\kernel32.dll")
    nn = get_exports(SYSTEM + r"\ntdll.dll")
    kimg, kn_, ks = build(kn, "kernel32.dll", 0x7FF800000000)
    nimg, nn_, ns = build(nn, "ntdll.dll", 0x7FF900000000)
    open(base + r"\fake_kernel32.bin", "wb").write(kimg)
    open(base + r"\fake_ntdll.bin", "wb").write(nimg)
    print("kernel32 names", kn_, "image", len(kimg), "stub_off", hex(ks))
    print("ntdll names", nn_, "image", len(nimg), "stub_off", hex(ns))
