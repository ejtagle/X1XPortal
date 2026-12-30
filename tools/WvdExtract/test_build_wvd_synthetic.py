#!/usr/bin/env python3
# test_build_wvd_synthetic.py — prove the WVD v2 assembly -> pywidevine Device.load pipeline
# works end-to-end with a synthetic (self-built, unsigned) device identity. This validates the
# FORMAT/layout that build_wvd.py produces, independent of any real extracted key material.
import struct, os, sys
from Crypto.PublicKey import RSA
import pywidevine.license_protocol_pb2 as p
from pywidevine.device import Device, DeviceTypes

def main():
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.environ.get('TEMP', '.'), 'test_device.wvd')

    # 1) test RSA keypair (PKCS#1 DER, same export build_wvd.py uses)
    key = RSA.generate(2048)
    der = key.export_key('DER')                       # private key PKCS#1 DER
    pub_der = key.publickey().export_key('DER')       # SubjectPublicKeyInfo

    # 2) DrmCertificate (public_key = device public key; system_id required by Device)
    drc = p.DrmCertificate()
    drc.serial_number = b'\x17\x05\xb9\x17'
    drc.creation_time_seconds = 1700000000
    drc.expiration_time_seconds = 4102444800
    drc.public_key = pub_der
    drc.system_id = 2
    drc.provider_id = b'widevine.test'
    drc_bytes = drc.SerializeToString()
    assert p.DrmCertificate.FromString(drc_bytes).SerializeToString() == drc_bytes, 'drc roundtrip'

    # 3) SignedDrmCertificate (signature left empty — Device.load parses, does not verify)
    sdc = p.SignedDrmCertificate()
    sdc.drm_certificate = drc_bytes
    sdc_bytes = sdc.SerializeToString()
    assert p.SignedDrmCertificate.FromString(sdc_bytes).SerializeToString() == sdc_bytes, 'sdc roundtrip'

    # 4) ClientIdentification with token = SignedDrmCertificate
    ci = p.ClientIdentification()
    ci.token = sdc_bytes
    cid = ci.SerializeToString()
    assert p.ClientIdentification.FromString(cid).SerializeToString() == cid, 'cid roundtrip'

    # 5) WVD v2 layout (exactly as build_wvd.py writes it)
    wvd = b'WVD'
    wvd += bytes([2])          # version
    wvd += bytes([1])          # type_ : CHROME = 1
    wvd += bytes([3])          # security_level : L3
    wvd += bytes([0])          # flags (Padded(1, COptional(BitStruct(Padding(8)))) => 1 byte)
    wvd += struct.pack('>H', len(der)) + der
    wvd += struct.pack('>H', len(cid)) + cid

    with open(out, 'wb') as f:
        f.write(wvd)
    print(f'wrote {out} ({len(wvd)} bytes): key={len(der)}B cid={len(cid)}B')

    # 6) validate with pywidevine
    dev = Device.load(out)
    print('DEVICE LOADED OK')
    print('  type           :', dev.type)
    print('  security_level :', dev.security_level)
    print('  system_id      :', dev.system_id)
    print('  private_key n  :', dev.private_key.n.bit_length(), 'bits, e =', dev.private_key.e)
    print('  client_id.token:', len(dev.client_id.token), 'bytes (SignedDrmCertificate)')
    # confirm the embedded cert public key matches the private key
    sdc2 = p.SignedDrmCertificate(); sdc2.ParseFromString(dev.client_id.token)
    drc2 = p.DrmCertificate(); drc2.ParseFromString(sdc2.drm_certificate)
    pub2 = RSA.importKey(drc2.public_key)
    print('  cert pubkey == priv pubkey:', pub2.n == dev.private_key.n and pub2.e == dev.private_key.e)
    return 0

if __name__ == '__main__':
    sys.exit(main())
