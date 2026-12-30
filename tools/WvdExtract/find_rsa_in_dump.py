#!/usr/bin/env python3
# find_rsa_in_dump.py — scan a guest-memory dump (ELF core from QEMU
# `dump-guest-memory`, or a raw flat image) for Widevine device RSA private keys.
#
#   python find_rsa_in_dump.py <dumpfile> [--raw]
#
# Strategy:
#  * Anchor on the PKCS#1 RSAPrivateKey DER signature for an RSA-1024 key:
#        version INTEGER 0  ->  02 01 00
#        modulus n (1024b, high bit set => leading 0x00, content 129=0x81 bytes)
#                            ->  02 81 81 00 <128 bytes>
#    so the byte run  02 01 00 02 81 81 00  is a near-unique anchor. Also try the
#    looser  02 81 81 00  and an e=65537 anchor (02 03 01 00 01).
#  * For each candidate, parse the full SEQUENCE of 9 INTEGERs and validate:
#        p*q == n   and   pow(pow(m,d,n),e,n) == m   (m = 65537)
#  * Fallback raw scan: report windows around e=65537 markers for manual review.
# Prints every valid key with its file offset + guest physical address (ELF).
import struct, sys

def parse_int(b, p):
    """Parse a DER INTEGER at b[p:] -> (value_bytes, next_p) or None."""
    if p >= len(b) or b[p] != 0x02:
        return None
    p += 1
    if p >= len(b):
        return None
    lb = b[p]; p += 1
    if lb & 0x80:
        n = lb & 0x7F
        if n == 0 or n > 4 or p + n > len(b):
            return None
        lb = int.from_bytes(b[p:p+n], 'big'); p += n
    if lb == 0 or p + lb > len(b):
        return None
    val = b[p:p+lb]; p += lb
    # strip leading zeros for the integer value, keep raw too
    v = int.from_bytes(val.lstrip(b'\x00') or b'\x00', 'big')
    return (val, v, p)

def try_parse_rsapri(b, seq_content_start):
    """Try to parse 9 INTEGERs starting at seq_content_start. Return dict or None."""
    p = seq_content_start
    ints = []
    for _ in range(9):
        r = parse_int(b, p)
        if r is None:
            return None
        raw, v, p = r
        ints.append((raw, v))
    (vr, ver), (nr, n), (er, e), (dr, d), (pr_, pv), (qr, qv), (dpr, dp), (dqr, dq), (qir, qi) = ints
    if ver != 0:
        return None
    if e != 65537 and e != 3:
        # unusual e; still allow but note
        pass
    # validate p*q == n
    if pv * qv != n or pv <= 1 or qv <= 1:
        return None
    # validate d: round-trip raw RSA with m=65537
    m = 65537
    if m >= n:
        return None
    s = pow(m, d, n)
    if pow(s, e, n) != m:
        return None
    return dict(n=n, e=e, d=d, p=pv, q=qv, dP=dp, dQ=dq, qInv=qi,
                n_raw=nr, e_raw=er, d_raw=dr, p_raw=pr_, q_raw=qr)

def scan_blob(data, base_pa, label, results):
    # Anchor 1: version0 + n-header (PKCS#1 RSAPrivateKey, RSA-1024)
    anchor = bytes.fromhex('02010002818100')
    i = 0
    seen = set()
    while True:
        i = data.find(anchor, i)
        if i < 0:
            break
        # SEQUENCE header should be 4 bytes before the version INTEGER
        seq_hdr = i - 4
        key = None
        if seq_hdr >= 0 and data[seq_hdr] == 0x30 and data[seq_hdr+1] == 0x82:
            slen = (data[seq_hdr+2] << 8) | data[seq_hdr+3]
            content_start = seq_hdr + 4
            if content_start + slen <= len(data) + 64:
                key = try_parse_rsapri(data, content_start)
        if key is None:
            # maybe n-header without version prefix; try parsing n at i+3 then rest
            r = parse_int(data, i + 3)  # skip to modulus INTEGER after a stray version
            # fall through to loose anchor handling below
        if key is not None:
            sig = (key['n'], key['d'])
            if sig not in seen:
                seen.add(sig)
                results.append((label, base_pa + i, key))
                print(f"[KEY] {label} file_off=0x{i:x} guest_pa=0x{base_pa+i:x} "
                      f"n={key['n'].bit_length()}b e={key['e']} p={key['p'].bit_length()}b q={key['q'].bit_length()}b")
        i += 1

    # Anchor 2: loose n-header 02 81 81 00 (in case version differs / PKCS#8 offsets)
    anchor2 = bytes.fromhex('02818100')
    i = 0
    while True:
        i = data.find(anchor2, i)
        if i < 0:
            break
        # try: this is the modulus INTEGER; parse n then e,d,p,q,... assuming we are
        # at the start of the modulus INTEGER inside a SEQUENCE whose content began earlier.
        r = parse_int(data, i)
        if r:
            nr, n, p2 = r
            rest = []
            pp = p2
            ok = True
            for _ in range(8):
                rr = parse_int(data, pp)
                if rr is None:
                    ok = False; break
                rest.append(rr); pp = rr[2]
            if ok and len(rest) >= 8:
                e = rest[0][1]; d = rest[1][1]; pv = rest[2][1]; qv = rest[3][1]
                if pv * qv == n and pv > 1:
                    m = 65537
                    try:
                        if pow(pow(m, d, n), e, n) == m:
                            sig = (n, d)
                            if sig not in seen:
                                seen.add(sig)
                                results.append((label, base_pa + i - 3, dict(n=n,e=e,d=d,p=pv,q=qv)))
                                print(f"[KEY-loose] {label} file_off=0x{i:x} guest_pa=0x{base_pa+i-3:x} n={n.bit_length()}b e={e}")
                    except Exception:
                        pass
        i += 1

def main():
    if len(sys.argv) < 2:
        print("usage: find_rsa_in_dump.py <dumpfile> [--raw]"); return 2
    path = sys.argv[1]
    raw_mode = '--raw' in sys.argv[2:]
    data = open(path, 'rb').read()
    print(f"loaded {path}: {len(data)} bytes ({len(data)/(1024*1024):.1f} MB)")
    results = []
    if not raw_mode and data[:4] == b'\x7fELF':
        # ELF core: iterate PT_LOAD program headers
        ei_data = data[5]; endian = '<' if ei_data == 1 else '>'
        # 64-bit ELF core header
        e_phoff = struct.unpack_from(endian+'Q', data, 0x20)[0]
        e_phentsize = struct.unpack_from(endian+'H', data, 0x36)[0]
        e_phnum = struct.unpack_from(endian+'H', data, 0x38)[0]
        print(f"ELF core: {e_phnum} program headers at 0x{e_phoff:x}")
        for k in range(e_phnum):
            off = e_phoff + k*e_phentsize
            p_type = struct.unpack_from(endian+'I', data, off)[0]
            if p_type != 1:  # PT_LOAD
                continue
            p_offset = struct.unpack_from(endian+'Q', data, off+0x08)[0]
            p_vaddr  = struct.unpack_from(endian+'Q', data, off+0x10)[0]
            p_paddr  = struct.unpack_from(endian+'Q', data, off+0x18)[0]
            p_filesz = struct.unpack_from(endian+'Q', data, off+0x20)[0]
            addr = p_paddr if p_paddr else p_vaddr
            seg = data[p_offset:p_offset+p_filesz]
            if len(seg) < 64:
                continue
            scan_blob(seg, addr, f"seg@pa{addr:#x}", results)
    else:
        scan_blob(data, 0, "raw", results)

    # Fallback: e=65537 raw markers (context windows) for manual review
    print("\n--- e=65537 (01 00 01) marker contexts (first 20) ---")
    em = bytes.fromhex('010001')
    i = 0; c = 0
    while c < 20:
        i = data.find(em, i)
        if i < 0: break
        ctx = data[max(0,i-8):i+40]
        print(f"  off=0x{i:x}: {ctx.hex()}")
        i += 1; c += 1
    print(f"\nTOTAL valid RSA private keys found: {len(results)}")
    return 0

if __name__ == '__main__':
    sys.exit(main())
