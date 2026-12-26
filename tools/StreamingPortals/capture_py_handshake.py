#!/usr/bin/env python3
"""Capture the exact POST body/headers the Python tv.py RSA handshake sends."""
import base64, json, sys, random
sys.path.insert(0, r"C:\Users\ejtagle\AppData\Local\Temp\nf-msl-src")

from modules.msl.tv import MSL_TV

class FakeResponse:
    status_code = 400
    text = ""

class FakeSession:
    def __init__(self):
        self.cookies = {}
        self.headers = {}
    def post(self, url, data=None, headers=None, timeout=30, **kw):
        print(f"URL: {url}")
        print("HEADERS:")
        for k, v in (headers or {}).items():
            print(f"  {k}: {v}")
        print(f"\nBODY ({len(data)} bytes):")
        print(data)
        print("\n--- decoded chunks ---")
        # The body is two concatenated JSON objects.
        decoder = json.JSONDecoder()
        idx = 0
        while idx < len(data):
            obj, end = decoder.raw_decode(data, idx)
            print(f"chunk {idx}: {json.dumps(obj)[:400]}")
            if "headerdata" in obj:
                print("  headerdata decoded:", base64.b64decode(obj["headerdata"]).decode())
            if "payload" in obj:
                print("  payload decoded:", base64.b64decode(obj["payload"]).decode())
            idx = end
            while idx < len(data) and data[idx] in " \t\r\n":
                idx += 1
        return FakeResponse()

sid = "0123456789abcdef"
suffix = "A" * 64
sender = f"NFANDROID2-PRV-NVIDIASHIELDANDROIDTV2019-NVIDISHIELD=ANDROID=TV-{sid}-{suffix}"
try:
    MSL_TV.handshake(
        msl_keys_path="/tmp/msl_keys_test.json",
        session=FakeSession(),
        sender=sender,
        cdm=None,
        cdm_device=None,
        new_msl=True,
        cookies={},
        drm="widevine",
    )
except Exception as ex:
    print(f"\n(exit as expected: {type(ex).__name__}: {ex})")
