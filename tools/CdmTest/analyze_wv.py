#!/usr/bin/env python3
"""Deep analysis of the Widevine challenge.bin and license.bin."""
import sys, struct, os

def read_varint(buf, pos):
    result = 0; shift = 0
    while True:
        b = buf[pos]; pos += 1
        result |= (b & 0x7F) << shift
        if not (b & 0x80): return result, pos
        shift += 7

def parse_fields(buf):
    pos = 0; out = []
    while pos < len(buf):
        try: key, pos = read_varint(buf, pos)
        except IndexError: break
        field = key >> 3; wt = key & 7
        if wt == 0:
            val, pos = read_varint(buf, pos); out.append((field, wt, val))
        elif wt == 2:
            length, pos = read_varint(buf, pos)
            val = buf[pos:pos+length]; pos += length
            out.append((field, wt, val))
        elif wt == 1:
            val = struct.unpack('<Q', buf[pos:pos+8])[0]; pos += 8; out.append((field, wt, val))
        elif wt == 5:
            val = struct.unpack('<I', buf[pos:pos+4])[0]; pos += 4; out.append((field, wt, val))
        else: break
    return out

def hexs(b, n=32): return b[:n].hex() + ('...' if len(b)>n else '')

base = sys.argv[1] if len(sys.argv) > 1 else "."
ch = open(os.path.join(base, "challenge.bin"), "rb").read()
lic = open(os.path.join(base, "license.bin"), "rb").read()

print(f"challenge.bin: {len(ch)} bytes")
print(f"license.bin: {len(lic)} bytes")
print()

# SignedMessage (challenge)
sm = parse_fields(ch)
print("=== SignedMessage (challenge) ===")
msg = None
for f, wt, val in sm:
    if f == 1: print(f"  type = {val}")
    if f == 2: msg = val
    if f == 3: print(f"  signature ({len(val)} bytes) = {hexs(val)}")
    if f == 9: print(f"  oemcrypto_core_message ({len(val)} bytes) = {hexs(val)}")
print()

# LicenseRequest
lr = parse_fields(msg)
print("=== LicenseRequest ===")
client_id = None; content_id = None
for f, wt, val in lr:
    if f == 1: client_id = val
    if f == 2: content_id = val
    if f == 3: print(f"  type = {val} (1=NEW,2=RENEWAL,3=RELEASE)")
    if f == 4: print(f"  request_time = {val}")
    if f == 6: print(f"  protocol_version = {val}")
    if f == 7: print(f"  key_control_nonce = {val}")
print()

# ClientIdentification
ci = parse_fields(client_id)
print("=== ClientIdentification ===")
vmp_data = None
for f, wt, val in ci:
    if f == 1: print(f"  type = {val} (0=KEYBOX,1=DRM_DEVICE_CERTIFICATE)")
    if f == 2: print(f"  token ({len(val)} bytes) = {hexs(val, 48)}")
    if f == 3:
        nv = parse_fields(val)
        name = next((v for nf,wt2,v in nv if nf==1), b'?')
        value = next((v for nf,wt2,v in nv if nf==2), b'?')
        print(f"  client_info: {name.decode(errors='replace')} = {value.decode(errors='replace')}")
    if f == 6:
        caps = parse_fields(val)
        print("  client_capabilities:")
        for cf, cwt, cval in caps:
            print(f"    f{cf} = {cval}")
    if f == 7:
        vmp_data = val
        print(f"  vmp_data PRESENT ({len(val)} bytes) = {hexs(val, 48)}")
    if f == 8:
        print(f"  device_credentials ({len(val)} bytes)")
print(f"  >>> vmp_data present: {vmp_data is not None}")
print()

# ContentIdentification
cid = parse_fields(content_id)
print("=== ContentIdentification ===")
for f, wt, val in cid:
    if f == 1:
        wp = parse_fields(val)
        print("  WidevinePsshData:")
        for pf, pwt, pval in wp:
            if pf == 1: print(f"    pssh_data ({len(pval)} bytes) = {hexs(pval, 48)}")
            if pf == 2: print(f"    license_type = {pval}")
            if pf == 3: print(f"    request_id ({len(pval)} bytes) = {hexs(pval)}")
    if f == 4:
        idata = parse_fields(val)
        print("  InitData:")
        for df, dwt, dval in idata:
            if df == 1: print(f"    init_data_type = {dval}")
            if df == 2: print(f"    init_data ({len(dval)} bytes) = {hexs(dval, 48)}")
            if df == 3: print(f"    license_type = {dval}")
            if df == 4: print(f"    request_id ({len(dval)} bytes) = {hexs(dval)}")
print()

# License response
sm2 = parse_fields(lic)
print("=== SignedMessage (license) ===")
lmsg = None
for f, wt, val in sm2:
    if f == 1: print(f"  type = {val} (2=LICENSE)")
    if f == 2: lmsg = val
    if f == 3: print(f"  signature ({len(val)} bytes) = {hexs(val)}")
    if f == 4: print(f"  session_key ({len(val)} bytes) = {hexs(val)}")
    if f == 7:
        vi = parse_fields(val)
        for vf, vwt, vval in vi:
            if vf == 1: print(f"  license_sdk_version = {vval.decode(errors='replace')}")
            if vf == 2: print(f"  license_service_version = {vval.decode(errors='replace')}")
    if f == 8: print(f"  session_key_type = {val}")
    if f == 9: print(f"  oemcrypto_core_message ({len(val)} bytes) = {hexs(val, 48)}")
print()

licm = parse_fields(lmsg)
print("=== License ===")
for f, wt, val in licm:
    if f == 1:
        li = parse_fields(val)
        print("  LicenseIdentification:")
        for lf, lwt, lval in li:
            if lf == 1: print(f"    request_id ({len(lval)} bytes) = {hexs(lval)}")
            if lf == 2: print(f"    session_id ({len(lval)} bytes) = {hexs(lval)}")
            if lf == 4: print(f"    type = {lval}")
            if lf == 5: print(f"    version = {lval}")
    if f == 2:
        pol = parse_fields(val)
        print("  Policy:")
        for pf, pwt, pval in pol:
            print(f"    f{pf} = {pval}")
    if f == 3:
        kc = parse_fields(val)
        ktype = next((v for kf,kwt,v in kc if kf==4), None)
        label = next((v.decode(errors='replace') for kf,kwt,v in kc if kf==12), '')
        print(f"  KeyContainer type={ktype} label={label}:")
        for kf, kwt, kval in kc:
            if kf == 1: print(f"    id ({len(kval)} bytes) = {hexs(kval)}")
            if kf == 2: print(f"    iv ({len(kval)} bytes) = {hexs(kval)}")
            if kf == 3: print(f"    key ({len(kval)} bytes) = {hexs(kval)}")
            if kf == 4: print(f"    type = {kval}")
            if kf == 5: print(f"    level = {kval}")
            if kf == 6:
                op = parse_fields(kval)
                print(f"    required_protection: {[(of,ov) for of,owt,ov in op]}")
            if kf == 8:
                kctrl = parse_fields(kval)
                for cf, cwt, cval in kctrl:
                    if cf == 1: print(f"    key_control_block ({len(cval)} bytes) = {hexs(cval)}")
                    if cf == 2: print(f"    key_control iv ({len(cval)} bytes) = {hexs(cval)}")
    if f == 4: print(f"  license_start_time = {val}")
    if f == 7: print(f"  protection_scheme = {val}")
    if f == 10: print(f"  platform_verification_status = {val}")
