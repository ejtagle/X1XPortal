#!/usr/bin/env python3
"""Decode Widevine challenge.bin and license.bin (protobuf wire format)."""
import sys, struct

def read_varint(buf, pos):
    result = 0
    shift = 0
    while True:
        b = buf[pos]; pos += 1
        result |= (b & 0x7F) << shift
        if not (b & 0x80):
            return result, pos
        shift += 7

def parse_fields(buf):
    """Yield (field_number, wire_type, value) where value is int for varint,
    bytes for length-delimited."""
    pos = 0
    out = []
    while pos < len(buf):
        try:
            key, pos = read_varint(buf, pos)
        except IndexError:
            break
        field = key >> 3
        wt = key & 7
        if wt == 0:
            val, pos = read_varint(buf, pos)
            out.append((field, wt, val))
        elif wt == 2:
            length, pos = read_varint(buf, pos)
            val = buf[pos:pos+length]; pos += length
            out.append((field, wt, val))
        elif wt == 1:
            val = struct.unpack('<Q', buf[pos:pos+8])[0]; pos += 8
            out.append((field, wt, val))
        elif wt == 5:
            val = struct.unpack('<I', buf[pos:pos+4])[0]; pos += 4
            out.append((field, wt, val))
        else:
            break
    return out

def show(buf, indent=0, label=""):
    pad = "  " * indent
    fields = parse_fields(buf)
    if label:
        print(f"{pad}[{label}] {len(buf)} bytes, {len(fields)} fields")
    for f, wt, val in fields:
        if wt == 0:
            print(f"{pad}  f{f} (varint) = {val} (0x{val:X})")
        elif wt == 2:
            # try to render as text if printable
            try:
                txt = val.decode('utf-8')
                if all(32 <= ord(c) < 127 for c in txt):
                    print(f"{pad}  f{f} (bytes,{len(val)}) = '{txt}'")
                    continue
            except Exception:
                pass
            print(f"{pad}  f{f} (bytes,{len(val)}) = {val[:24].hex()}{'...' if len(val)>24 else ''}")
        elif wt == 1:
            print(f"{pad}  f{f} (fixed64) = {val}")
        elif wt == 5:
            print(f"{pad}  f{f} (fixed32) = {val}")
    return fields

def decode_signed_message(buf):
    print("=== SignedMessage ===")
    fields = show(buf, 0, "SignedMessage")
    msg_type = None
    msg = None
    for f, wt, val in fields:
        if f == 1 and wt == 0: msg_type = val
        if f == 2 and wt == 2: msg = val
    print(f"  -> type = {msg_type}")
    return msg_type, msg

def decode_license_request(msg):
    print("\n=== LicenseRequest (msg) ===")
    fields = show(msg, 1, "LicenseRequest")
    for f, wt, val in fields:
        if f == 1 and wt == 2:
            print("\n--- ClientIdentification (f1) ---")
            ci = show(val, 2, "ClientIdentification")
            for cf, cwt, cval in ci:
                if cf == 7 and cwt == 2:
                    print("\n--- vmp_data (f7) ---")
                    show(cval, 3, "VmpData")
                if cf == 6 and cwt == 2:
                    print("\n--- client_capabilities (f6) ---")
                    show(cval, 3, "ClientCapabilities")
        if f == 2 and wt == 2:
            print("\n--- ContentIdentification (f2) ---")
            ci = show(val, 2, "ContentIdentification")
            for cf, cwt, cval in ci:
                if cf == 1 and cwt == 2:
                    print("\n--- WidevinePsshData (f1) ---")
                    show(cval, 3, "WidevinePsshData")
                if cf == 4 and cwt == 2:
                    print("\n--- InitData (f4) ---")
                    show(cval, 3, "InitData")
        if f == 6 and wt == 0:
            print(f"  protocol_version = {val}")
        if f == 4 and wt == 0:
            print(f"  request_time = {val}")

def decode_license(msg):
    print("\n=== License (msg) ===")
    fields = show(msg, 1, "License")
    for f, wt, val in fields:
        if f == 1 and wt == 2:
            print("\n--- LicenseIdentification (f1) ---")
            show(val, 2, "LicenseIdentification")
        if f == 2 and wt == 2:
            print("\n--- Policy (f2) ---")
            show(val, 2, "Policy")
        if f == 3 and wt == 2:
            print("\n--- KeyContainer (f3) ---")
            kc = show(val, 2, "KeyContainer")
            for kf, kwt, kval in kc:
                if kf == 6 and kwt == 2:
                    print("\n  --- required_protection (f6) ---")
                    show(kval, 3, "OutputProtection")
                if kf == 8 and kwt == 2:
                    print("\n  --- key_control (f8) ---")
                    show(kval, 3, "KeyControl")
        if f == 10 and wt == 2:
            print("\n--- PlatformVerificationStatus (f10) ---")
            show(val, 2, "PlatformVerificationStatus")

if __name__ == "__main__":
    import os
    base = sys.argv[1] if len(sys.argv) > 1 else "."
    ch = open(os.path.join(base, "challenge.bin"), "rb").read()
    lic = open(os.path.join(base, "license.bin"), "rb").read()
    mt, msg = decode_signed_message(ch)
    decode_license_request(msg)
    print("\n" + "="*60)
    mt2, msg2 = decode_signed_message(lic)
    decode_license(msg2)
