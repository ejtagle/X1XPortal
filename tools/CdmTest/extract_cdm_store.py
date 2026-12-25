#!/usr/bin/env python3
"""Extract and decode the Widevine CDM device certificate from CdmStorage.db."""
import sqlite3, struct, os, sys

db = os.path.expandvars(r"%LOCALAPPDATA%\Google\Chrome\User Data\Default\CdmStorage.db")
conn = sqlite3.connect(db)
cur = conn.cursor()
cur.execute("SELECT storage_key, cdm_type, file_name, data, file_size, last_modified FROM cdm_storage")
rows = cur.fetchall()
print(f"{len(rows)} row(s)")
for sk, ct, fn, data, size, lm in rows:
    print(f"storage_key={sk!r}")
    print(f"cdm_type={ct!r} (hex={ct.hex()})")
    print(f"file_name={fn!r}")
    print(f"data size={size} bytes, last_modified={lm}")
    print(f"data hex (first 96): {data[:96].hex()}")
    print()
    # Decode as protobuf-ish: the blob is likely a DrmCertificate or keybox
    # Try to parse as protobuf fields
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
    print("--- top-level fields ---")
    for f, wt, val in parse_fields(data):
        if wt == 2:
            print(f"  f{f} (bytes,{len(val)}) = {val[:48].hex()}{'...' if len(val)>48 else ''}")
        elif wt == 0:
            print(f"  f{f} (varint) = {val}")
    print()
    # nested
    for f, wt, val in parse_fields(data):
        if wt == 2 and len(val) > 4:
            try:
                sub = parse_fields(val)
                if sub:
                    print(f"  f{f} nested:")
                    for sf, swt, sval in sub:
                        if swt == 2:
                            print(f"    f{sf} (bytes,{len(sval)}) = {sval[:40].hex()}{'...' if len(sval)>40 else ''}")
                        elif swt == 0:
                            print(f"    f{sf} (varint) = {sval}")
            except Exception:
                pass
