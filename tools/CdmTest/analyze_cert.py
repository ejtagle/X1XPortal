#!/usr/bin/env python3
"""Decode the Widevine device certificate and OEMCrypto core message."""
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

# SignedMessage (challenge) -> LicenseRequest -> ClientIdentification -> token
sm = parse_fields(ch)
msg = next(v for f,wt,v in sm if f==2)
lr = parse_fields(msg)
client_id = next(v for f,wt,v in lr if f==1)
ci = parse_fields(client_id)
token = next(v for f,wt,v in ci if f==2)

print(f"=== ClientIdentification token ({len(token)} bytes) ===")
print(f"first bytes: {hexs(token, 64)}")
print()

# The token is a DrmCertificate. Decode it.
# DrmCertificate fields (from pywidevine proto):
#  type=1 (ServiceType), algorithm=2, encryption_key=3, ...
# Actually it's often a SignedDrmCertificate wrapping a DrmCertificate.
# Let's just dump the top-level fields.
print("--- token top-level fields ---")
for f, wt, val in parse_fields(token):
    if wt == 2:
        print(f"  f{f} (bytes,{len(val)}) = {hexs(val, 48)}")
    elif wt == 0:
        print(f"  f{f} (varint) = {val}")
print()

# Try to find the base64 certificate inside. DrmCertificate has a field
# that contains the actual X.509-like certificate. Let's look for nested structures.
# Decode one level deeper for each bytes field.
print("--- nested decode ---")
for f, wt, val in parse_fields(token):
    if wt == 2 and len(val) > 4:
        try:
            sub = parse_fields(val)
            if sub:
                print(f"  f{f} nested fields:")
                for sf, swt, sval in sub:
                    if swt == 2:
                        # try to decode as text
                        try:
                            txt = sval.decode('utf-8')
                            if all(32 <= ord(c) < 127 for c in txt) and len(txt) > 3:
                                print(f"    f{sf} (text,{len(sval)}) = '{txt}'")
                                continue
                        except: pass
                        print(f"    f{sf} (bytes,{len(sval)}) = {hexs(sval, 40)}")
                    elif swt == 0:
                        print(f"    f{sf} (varint) = {sval}")
        except Exception as e:
            pass
print()

# OEMCrypto core message from license (f9, 256 bytes)
sm2 = parse_fields(lic)
oem_msg = next((v for f,wt,v in sm2 if f==9), None)
if oem_msg:
    print(f"=== OEMCrypto core message ({len(oem_msg)} bytes) ===")
    print(hexs(oem_msg, 64))
    # Parse as a sequence of u32 fields
    print("--- as u32 sequence ---")
    for i in range(0, min(len(oem_msg), 64), 4):
        v = struct.unpack('>I', oem_msg[i:i+4])[0]
        print(f"  [{i:3d}] 0x{v:08X} ({v})")
    print()

# OEMCrypto core message from challenge (f9, 20 bytes)
oem_ch = next((v for f,wt,v in sm if f==9), None)
if oem_ch:
    print(f"=== OEMCrypto core message (challenge, {len(oem_ch)} bytes) ===")
    print(hexs(oem_ch))
    for i in range(0, len(oem_ch), 4):
        v = struct.unpack('>I', oem_ch[i:i+4])[0]
        print(f"  [{i:3d}] 0x{v:08X} ({v})")
