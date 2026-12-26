#!/usr/bin/env python3
"""Live test of the Python reference RSA handshake (cdm=None)."""
import random, string, sys
sys.path.insert(0, r"C:\Users\ejtagle\AppData\Local\Temp\nf-msl-src")
import requests
from modules.msl.tv import MSL_TV

sid = "0123456789abcdef"
suffix = "".join(random.choice(string.ascii_letters + string.digits) for _ in range(64))
sender = f"NFANDROID2-PRV-NVIDIASHIELDANDROIDTV2019-NVIDISHIELD=ANDROID=TV-{sid}-{suffix}"
print(f"ESN: {sender}")
try:
    keys = MSL_TV.handshake(
        msl_keys_path="/tmp/msl_keys_live.json",
        session=requests.Session(),
        sender=sender,
        cdm=None,
        cdm_device=None,
        new_msl=True,
        cookies={},
        drm="widevine",
    )
    print(f"HANDSHAKE OK: mastertoken present={bool(keys.mastertoken)}")
    print(f"  encryption_key len={len(keys.encryption_key) if keys.encryption_key else None}")
    print(f"  signing_key len={len(keys.signing_key) if keys.signing_key else None}")
except Exception as ex:
    print(f"HANDSHAKE FAILED: {type(ex).__name__}: {ex}")
