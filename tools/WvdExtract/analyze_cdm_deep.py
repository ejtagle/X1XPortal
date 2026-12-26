#!/usr/bin/env python3
"""Deep analysis of internal CDM data structure."""
import os, struct
from Crypto.Cipher import AES, PKCS1_OAEP
from Crypto.PublicKey import RSA
from Crypto.Util import Padding
import pywidevine.license_protocol_pb2 as p

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')
def rd(name):
    path = os.path.join(tmp, name)
    return open(path, 'rb').read() if os.path.exists(path) else None

# Load regions
data = rd('mem_regions.bin')
pos = 0
count = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
regions = []
for i in range(count):
    off = struct.unpack('<Q', data[pos:pos+8])[0]; pos += 8
    ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    regions.append((off, data[pos:pos+ln])); pos += ln

def read_len(b, p):
    if (b[p] & 0x80) == 0:
        return b[p], p + 1
    n = b[p] & 0x7f
    if n == 1: return b[p+1], p + 2
    if n == 2: return (b[p+1] << 8) | b[p+2], p + 3
    if n == 3: return (b[p+1] << 16) | (b[p+2] << 8) | b[p+3], p + 4
    raise ValueError('bad length')

# Extract n, e from region[0]
off, reg = regions[0]
sp = 12
assert reg[sp] == 0x30
sp += 1
seq_len, sp = read_len(reg, sp)
assert reg[sp] == 0x02
sp += 1
n_len, sp = read_len(reg, sp)
n = reg[sp:sp+n_len]; sp += n_len
n_int = int.from_bytes(n, 'big')
assert reg[sp] == 0x02
sp += 1
e_len, sp = read_len(reg, sp)
e = reg[sp:sp+e_len]; sp += e_len
e_int = int.from_bytes(e, 'big')
print(f'n={n_int.bit_length()} bits, e={e_int}')

# Skip to internal CDM data
if sp < len(reg) and reg[sp] == 0xa3:
    sp += 1
    x509_len, sp = read_len(reg, sp)
    sp += x509_len
if sp < len(reg) and reg[sp] == 0x30:
    sp += 1
    alg_len, sp = read_len(reg, sp)
    sp += alg_len
if sp < len(reg) and reg[sp] == 0x03:
    sp += 1
    bs_len, sp = read_len(reg, sp)
    sp += bs_len

cdm_data = reg[sp:]
print(f'\nInternal CDM data: {len(cdm_data)} bytes')
print('\nFull hex dump:')
for i in range(0, len(cdm_data), 16):
    row = cdm_data[i:i+16]
    hexs = ' '.join(f'{b:02x}' for b in row)
    # Try to interpret as ASCII
    ascii_repr = ''.join(chr(b) if 32 <= b < 127 else '.' for b in row)
    print(f'  {i:04x}: {hexs}  |{ascii_repr}|')

# Try to parse as a sequence of fields
print('\n=== Attempting to parse internal structure ===')
fp = 0
field_num = 0
while fp < len(cdm_data) and field_num < 30:
    # Try reading as 4-byte big-endian length
    if fp + 4 <= len(cdm_data):
        length = struct.unpack('>I', cdm_data[fp:fp+4])[0]
        if 0 < length < 1000 and fp + 4 + length <= len(cdm_data):
            chunk = cdm_data[fp+4:fp+4+length]
            print(f'  field[{field_num}] at {fp}: length={length} head={chunk[:16].hex()}')
            fp += 4 + length
            field_num += 1
            continue
    
    # Try reading as 2-byte big-endian length
    if fp + 2 <= len(cdm_data):
        length = struct.unpack('>H', cdm_data[fp:fp+2])[0]
        if 0 < length < 1000 and fp + 2 + length <= len(cdm_data):
            chunk = cdm_data[fp+2:fp+2+length]
            print(f'  field[{field_num}] at {fp}: length={length} (2-byte) head={chunk[:16].hex()}')
            fp += 2 + length
            field_num += 1
            continue
    
    # Otherwise, skip one byte
    fp += 1

# Scan for patterns that could be RSA components
print('\n=== Scanning for RSA key patterns ===')

# Look for INTEGER tags (0x02) followed by length
print('INTEGER tags found:')
ip = 0
while ip < len(cdm_data):
    if cdm_data[ip] == 0x02:
        try:
            ln, ip2 = read_len(cdm_data, ip + 1)
            if ip2 + ln <= len(cdm_data):
                val = cdm_data[ip2:ip2+ln]
                bits = int.from_bytes(val, 'big').bit_length()
                if bits >= 64:
                    print(f'  at {ip}: len={ln} bits={bits} head={val[:8].hex()}')
                ip = ip2 + ln
            else:
                ip += 1
        except Exception:
            ip += 1
    else:
        ip += 1

# Look for 256-byte runs (potential d)
print('\nPotential d candidates (256-byte runs with high entropy):')
for i in range(len(cdm_data) - 256 + 1):
    chunk = cdm_data[i:i+256]
    # Check if it looks like random data (high entropy)
    unique_bytes = len(set(chunk))
    if unique_bytes > 200:  # high entropy
        val = int.from_bytes(chunk, 'big')
        if val.bit_length() >= 2000:
            print(f'  at {i}: bits={val.bit_length()} unique_bytes={unique_bytes} head={chunk[:8].hex()}')
            if i > 300:  # only show first few
                break

# Look for 128-byte runs (potential p, q)
print('\nPotential p/q candidates (128-byte runs with high entropy):')
for i in range(len(cdm_data) - 128 + 1):
    chunk = cdm_data[i:i+128]
    unique_bytes = len(set(chunk))
    if unique_bytes > 100:  # high entropy
        val = int.from_bytes(chunk, 'big')
        if val.bit_length() >= 1000:
            print(f'  at {i}: bits={val.bit_length()} unique_bytes={unique_bytes} head={chunk[:8].hex()}')
            if i > 300:  # only show first few
                break
