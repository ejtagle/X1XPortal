#!/usr/bin/env python3
"""Independent Ed25519 -> X25519 test vector (SHA-512 last 32 bytes, clamp)."""
import base64, hashlib
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey
from cryptography.hazmat.primitives.serialization import Encoding, PrivateFormat, PublicFormat, NoEncryption

seed = bytes(range(32))  # deterministic seed 00 01 ... 1f
key = Ed25519PrivateKey.from_private_bytes(seed)
pem = key.private_bytes(Encoding.PEM, PrivateFormat.PKCS8, NoEncryption()).decode()
pub_pem = key.public_key().public_bytes(Encoding.PEM, PublicFormat.SubjectPublicKeyInfo).decode()
print("=== private PEM ===")
print(pem, end="")
print("=== public PEM ===")
print(pub_pem, end="")

der = base64.b64decode("".join(l for l in pem.splitlines() if not l.startswith("-----")))
print(f"DER len={len(der)} last32={der[-32:].hex()}")
h = hashlib.sha512(der[-32:]).digest()
scalar = bytearray(h[:32])
scalar[0] &= 0xF8
scalar[31] &= 0x7F
scalar[31] |= 0x40
expected = base64.b64encode(bytes(scalar)).decode()
print(f"expected X25519 private (base64): {expected}")

with open(r"C:\Users\ejtagle\AppData\Local\Temp\proton_test_priv.pem", "w") as f:
    f.write(pem)
print("wrote %TEMP%\\proton_test_priv.pem")
