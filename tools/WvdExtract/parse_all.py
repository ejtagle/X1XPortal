#!/usr/bin/env python3
"""Parse challenge/license files and internal CDM data structure."""
import os, struct
import pywidevine.license_protocol_pb2 as p

tmp = os.path.join(os.environ.get('TEMP', '.'), 'wvd_extract')
def rd(name):
    path = os.path.join(tmp, name)
    return open(path, 'rb').read() if os.path.exists(path) else None

# Parse licence_round1 (service certificate)
lic1 = rd('licence_round1.bin')
print(f'licence_round1.bin: {len(lic1)} bytes')
sm1 = p.SignedMessage(); sm1.ParseFromString(lic1)
print(f'  SignedMessage type={sm1.type}')
sdc = p.SignedDrmCertificate(); sdc.ParseFromString(sm1.msg)
print(f'  SignedDrmCertificate: drm_certificate len={len(sdc.drm_certificate)} signature len={len(sdc.signature)}')
drc = p.DrmCertificate(); drc.ParseFromString(sdc.drm_certificate)
print(f'  DrmCertificate: type={drc.type} serial={drc.serial_number.hex()} creation_time={drc.creation_time_seconds} provider_id={drc.provider_id}')
print(f'    public_key len={len(drc.public_key)}')
print(f'    system_id={drc.system_id}')
print(f'    service_types={list(drc.service_types)} algorithm={drc.algorithm} rot_id={drc.rot_id}')

# Parse challenge_round1 (LICENSE_REQUEST)
ch = rd('challenge_round1.bin')
print(f'\nchallenge_round1.bin: {len(ch)} bytes')
sm = p.SignedMessage(); sm.ParseFromString(ch)
print(f'  SignedMessage type={sm.type} session_key_type={sm.session_key_type}')
print(f'  msg len={len(sm.msg)} signature len={len(sm.signature)}')
print(f'  oemcrypto_core_message={sm.oemcrypto_core_message.hex()}')
lr = p.LicenseRequest(); lr.ParseFromString(sm.msg)
print(f'  LicenseRequest fields: {[f.name for f,_ in lr.ListFields()]}')
print(f'    type={lr.type} request_time={lr.request_time} protocol_version={lr.protocol_version} key_control_nonce={lr.key_control_nonce}')
has_cid = lr.HasField('client_id')
print(f'    client_id present={has_cid}')
eci = lr.encrypted_client_id
print(f'    encrypted_client_id fields: {[f.name for f,_ in eci.ListFields()]}')
print(f'      provider_id={eci.provider_id}')
print(f'      service_certificate_serial_number={eci.service_certificate_serial_number.hex()}')
print(f'      encrypted_client_id len={len(eci.encrypted_client_id)}')
print(f'      encrypted_client_id_iv={eci.encrypted_client_id_iv.hex()}')
print(f'      encrypted_privacy_key len={len(eci.encrypted_privacy_key)}')
print(f'      encrypted_privacy_key head={eci.encrypted_privacy_key[:32].hex()}')

# Parse licence_round2 (license)
lic2 = rd('licence_round2.bin')
print(f'\nlicence_round2.bin: {len(lic2)} bytes')
sm2 = p.SignedMessage(); sm2.ParseFromString(lic2)
print(f'  SignedMessage type={sm2.type} session_key_type={sm2.session_key_type}')
print(f'  session_key len={len(sm2.session_key)}')
license = p.License(); license.ParseFromString(sm2.msg)
print(f'  License fields: {[f.name for f,_ in license.ListFields()]}')
print(f'  id fields: {[f.name for f,_ in license.id.ListFields()]}')
if license.id.HasField('request_id'):
    print(f'  id.request_id={license.id.request_id.hex()}')
if license.id.HasField('session_id'):
    print(f'  id.session_id={license.id.session_id.hex()}')
if license.id.HasField('purchase_id'):
    print(f'  id.purchase_id={license.id.purchase_id.hex()}')
print(f'  id.type={license.id.type} version={license.id.version}')
print(f'  {len(license.key)} keys:')
for i, key in enumerate(license.key):
    print(f'    key[{i}]: fields={[f.name for f,_ in key.ListFields()]}')
    for fname, fval in key.ListFields():
        if isinstance(fval, bytes):
            print(f'      {fname}: len={len(fval)} head={fval[:16].hex()}')
        else:
            print(f'      {fname}: {fval}')
print(f'  policy: {license.policy}')
print(f'  protection_scheme={license.protection_scheme}')
print(f'  srm_requirement={license.srm_requirement} srm_update={license.srm_update}')
print(f'  platform_verification_status={license.platform_verification_status}')
print(f'  group_ids={list(license.group_ids)}')
print(f'  license_start_time={license.license_start_time}')
print(f'  remote_attestation_verified={license.remote_attestation_verified}')

# Parse challenge_round0
ch0 = rd('challenge_round0.bin')
print(f'\nchallenge_round0.bin: {len(ch0)} bytes')
print(f'  hex: {ch0.hex()}')

# Load memory regions
data = rd('mem_regions.bin')
pos = 0
count = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
regions = []
for i in range(count):
    off = struct.unpack('<Q', data[pos:pos+8])[0]; pos += 8
    ln = struct.unpack('<I', data[pos:pos+4])[0]; pos += 4
    regions.append((off, data[pos:pos+ln])); pos += ln
print(f'\n{count} memory regions loaded')
