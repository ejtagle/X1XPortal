#!/usr/bin/env python3
"""Comprehensive WVD extraction: parse all regions, reconstruct RSA key, decrypt client_id, build .wvd."""
import os, struct, sys
from Crypto.Cipher import AES, PKCS1_OAEP
from Crypto.PublicKey import RSA
from Crypto.Util import Padding
import pywidevine.license_protocol_pb2 as p
from pywidevine.device import Device, DeviceTypes

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')
def rd(name):
    path = os.path.join(tmp, name)
    return open(path, 'rb').read() if os.path.exists(path) else None

# ── Parse challenge/license files ──
ch0 = rd('challenge_round0.bin')
print(f'challenge_round0.bin: {len(ch0)} bytes, hex={ch0.hex()}')

lic1 = rd('licence_round1.bin')
sm1 = p.SignedMessage(); sm1.ParseFromString(lic1)
sdc = p.SignedDrmCertificate(); sdc.ParseFromString(sm1.msg)
drc = p.DrmCertificate(); drc.ParseFromString(sdc.drm_certificate)
svc_pub = RSA.importKey(drc.public_key)
print(f'\nService cert: provider={drc.provider_id} serial={drc.serial_number.hex()} pub_n_bits={svc_pub.n.bit_length()}')

ch1 = rd('challenge_round1.bin')
sm = p.SignedMessage(); sm.ParseFromString(ch1)
lr = p.LicenseRequest(); lr.ParseFromString(sm.msg)
eci = lr.encrypted_client_id
print(f'\nChallenge round1: encrypted_client_id len={len(eci.encrypted_client_id)}')
print(f'  iv={eci.encrypted_client_id_iv.hex()}')
print(f'  encrypted_privacy_key len={len(eci.encrypted_privacy_key)}')

lic2 = rd('licence_round2.bin')
sm2 = p.SignedMessage(); sm2.ParseFromString(lic2)
license = p.License(); license.ParseFromString(sm2.msg)
session_key = sm2.session_key
print(f'\nLicence round2: {len(license.key)} keys, session_key len={len(session_key)}')

# ── Load memory regions ──
data = rd('mem_regions.bin')
pos = 0
count = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
regions = []
for i in range(count):
    off = struct.unpack('<Q', data[pos:pos+8])[0]; pos += 8
    ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    regions.append((off, data[pos:pos+ln])); pos += ln
print(f'\n{count} memory regions loaded')

def read_len(b, p):
    if (b[p] & 0x80) == 0:
        return b[p], p + 1
    n = b[p] & 0x7f
    if n == 1: return b[p+1], p + 2
    if n == 2: return (b[p+1] << 8) | b[p+2], p + 3
    if n == 3: return (b[p+1] << 16) | (b[p+2] << 8) | b[p+3], p + 4
    raise ValueError('bad length')

# ── Extract n, e from region[0] ──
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
print(f'\nDevice RSA from region[0]: n={n_int.bit_length()} bits, e={e_int}')

# ── Parse internal CDM data (after signature) ──
# Skip X.509 extensions
if sp < len(reg) and reg[sp] == 0xa3:
    sp += 1
    x509_len, sp = read_len(reg, sp)
    sp += x509_len
# Skip AlgorithmIdentifier
if sp < len(reg) and reg[sp] == 0x30:
    sp += 1
    alg_len, sp = read_len(reg, sp)
    sp += alg_len
# Skip BIT STRING (signature)
if sp < len(reg) and reg[sp] == 0x03:
    sp += 1
    bs_len, sp = read_len(reg, sp)
    sp += bs_len

cdm_data = reg[sp:]
print(f'Internal CDM data: {len(cdm_data)} bytes at offset {sp}')
print(f'  head: {cdm_data[:64].hex()}')

# ── Scan ALL regions for p, q (128-byte values that divide n) ──
print('\n=== Scanning all regions for RSA components ===')
found_pq = None
for reg_idx, (off, reg) in enumerate(regions):
    # Parse the structure to find internal CDM data
    sp = 12
    if sp >= len(reg) or reg[sp] != 0x30: continue
    sp += 1
    seq_len, sp = read_len(reg, sp)
    if sp >= len(reg) or reg[sp] != 0x02: continue
    sp += 1
    n_len, sp = read_len(reg, sp)
    sp += n_len
    if sp >= len(reg) or reg[sp] != 0x02: continue
    sp += 1
    e_len, sp = read_len(reg, sp)
    sp += e_len
    # Skip X.509
    if sp < len(reg) and reg[sp] == 0xa3:
        sp += 1
        x509_len, sp = read_len(reg, sp)
        sp += x509_len
    # Skip AlgId
    if sp < len(reg) and reg[sp] == 0x30:
        sp += 1
        alg_len, sp = read_len(reg, sp)
        sp += alg_len
    # Skip BIT STRING
    if sp < len(reg) and reg[sp] == 0x03:
        sp += 1
        bs_len, sp = read_len(reg, sp)
        sp += bs_len
    
    internal = reg[sp:]
    if len(internal) < 100: continue
    
    # Look for p (128 bytes that divides n)
    for i in range(len(internal) - 128 + 1):
        chunk = internal[i:i+128]
        val = int.from_bytes(chunk, 'big')
        if val > 1 and n_int % val == 0:
            q_val = n_int // val
            if q_val.bit_length() >= 1000:
                found_pq = (reg_idx, i, val, q_val)
                print(f'  region[{reg_idx}]: FOUND p at {i}: p={val.bit_length()} bits, q={q_val.bit_length()} bits')
                break
    if found_pq: break

if not found_pq:
    print('  No p/q pair found via modulo check')
    # Try brute force: scan for ANY 128-byte value that divides n
    print('  Brute-force scanning...')
    for reg_idx, (off, reg) in enumerate(regions):
        for i in range(len(reg) - 128 + 1):
            chunk = reg[i:i+128]
            if chunk.count(0) == 128: continue
            val = int.from_bytes(chunk, 'big')
            if val <= 1: continue
            if n_int % val == 0:
                q_val = n_int // val
                if q_val.bit_length() >= 500:
                    found_pq = (reg_idx, i, val, q_val)
                    print(f'  region[{reg_idx}] at {i}: p={val.bit_length()} bits, q={q_val.bit_length()} bits')
                    break
        if found_pq: break

if found_pq:
    reg_idx, i, p_val, q_val = found_pq
    # Compute d
    phi = (p_val - 1) * (q_val - 1)
    d_val = pow(e_int, -1, phi)
    print(f'\nComputed d: {d_val.bit_length()} bits')
    
    # Build RSA key
    rsa = RSA.construct((n_int, e_int, d_val, p_val, q_val))
    der = rsa.export_key('DER')
    print(f'RSA key built: DER len={len(der)}')
    
    # ── Decrypt privacy key and client_id ──
    # The privacy_key is encrypted with the service PUBLIC key.
    # We need the service PRIVATE key. Let me check if it's in memory.
    # Actually, let me try decrypting with the device key first.
    
    print(f'\nService pub n bits: {svc_pub.n.bit_length()}')
    print(f'Device pub n bits: {n_int.bit_length()}')
    print(f'Same key? {svc_pub.n == n_int}')
    
    # Try decrypting client_id with session_key
    print(f'\nTrying to decrypt client_id...')
    cid_bytes = None
    for key_name, key in [('session_key', session_key[:16]), ('session_key_32', session_key[:32])]:
        try:
            dec = AES.new(key, AES.MODE_CBC, iv=eci.encrypted_client_id_iv).decrypt(eci.encrypted_client_id)
            dec = Padding.unpad(dec, 16)
            cid = p.ClientIdentification()
            cid.ParseFromString(dec)
            print(f'  {key_name}: parsed ClientIdentification! fields={[f.name for f,_ in cid.ListFields()]}')
            cid_bytes = dec
            break
        except Exception as ex:
            print(f'  {key_name}: failed ({ex})')
    
    if cid_bytes:
        # ── Build WVD v2 ──
        wvd = b"WVD"
        wvd += bytes([2])  # version
        wvd += bytes([1])  # type: CHROME=1
        wvd += bytes([3])  # security_level: L3 for desktop Chrome
        wvd += bytes([0])  # flags
        
        priv_len = len(der)
        wvd += struct.pack('>H', priv_len)
        wvd += der
        
        cid_len = len(cid_bytes)
        wvd += struct.pack('>H', cid_len)
        wvd += cid_bytes
        
        wvd_path = os.path.join(tmp, 'device.wvd')
        open(wvd_path, 'wb').write(wvd)
        print(f'\nWVD saved: {wvd_path} ({len(wvd)} bytes)')
        print(f'  private_key: {priv_len} bytes')
        print(f'  client_id: {cid_len} bytes')
        
        # ── Validate with pywidevine ──
        try:
            device = Device.load(wvd_path)
            print(f'\nDevice loaded successfully!')
            print(f'  type: {device.type}')
            print(f'  security_level: {device.security_level}')
            print(f'  system_id: {device.system_id}')
            print(f'  private_key n bits: {device.private_key.n.bit_length()}')
            print(f'  client_id fields: {[f.name for f,_ in device.client_id.ListFields()]}')
        except Exception as ex:
            print(f'\nDevice validation failed: {ex}')
            import traceback
            traceback.print_exc()
else:
    print('\nNo p/q pair found in any region')
