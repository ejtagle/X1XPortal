#!/usr/bin/env python3
"""Probe Disney+ explore API with anonymous DSS device token."""
import json, sys
import requests

API_KEY = "ZGlzbmV5JmFuZHJvaWQmMS4wLjA.bkeb0m230uUhv8qrAXuNu39tbE_mD5EEhM_NAcohjyA"
CLIENT_ID = "disney-svod-3d9324fc"
BASE = "https://disney.api.edge.bamgrid.com"

def device_headers(token=None):
    h = {
        "X-BAMSDK-Client-ID": CLIENT_ID,
        "X-BAMSDK-Platform": "android/google/handset",
        "X-BAMSDK-Version": "27.0.0",
        "X-Application-Version": "26.22.0",
        "X-DSS-Edge-Accept": "vnd.dss.edge+json; version=2",
        "User-Agent": "okhttp/4.12.0",
    }
    if token:
        h["Authorization"] = "Bearer " + token
    return h

def register_device():
    payload = {
        "operationName": "registerDevice",
        "query": "mutation registerDevice($registerDevice: RegisterDeviceInput!) { registerDevice(registerDevice: $registerDevice) { __typename } }",
        "variables": {"registerDevice": {
            "applicationRuntime": "google", "deviceFamily": "android", "deviceLanguage": "en",
            "deviceProfile": "handset", "devicePlatformId": "android", "metadata": None,
            "attributes": {"brand": "google", "manufacturer": "Google", "model": "Pixel 7",
                           "modelNumber": "Pixel 7", "operatingSystem": "Android",
                           "operatingSystemVersion": "15", "browserName": None, "browserVersion": None,
                           "osDeviceIds": [], "preloadAttributes": {"isPreloaded": True}},
        }},
    }
    r = requests.post(BASE + "/graph/v1/device/graphql", json=payload,
                      headers=device_headers(API_KEY), timeout=40)
    print(f"registerDevice: HTTP {r.status_code}")
    if not r.ok:
        print(r.text[:500]); sys.exit(1)
    doc = r.json()
    try:
        tok = doc["extensions"]["sdk"]["token"]["accessToken"]
        exp = doc["extensions"]["sdk"]["token"].get("expiresIn")
        region = doc["extensions"]["sdk"]["session"]["location"]["countryCode"]
        print(f"  token len={len(tok)} expiresIn={exp} region={region}")
        return tok, region
    except Exception as ex:
        print("  token parse failed:", ex); print(json.dumps(doc)[:800]); sys.exit(1)

def probe(label, method, url, params=None, token=None):
    print(f"\n=== {label} ===")
    print(f"  {method} {url} params={params}")
    try:
        r = requests.request(method, url, params=params, headers=device_headers(token), timeout=40)
        print(f"  HTTP {r.status_code} len={len(r.content)} ct={r.headers.get('content-type')}")
        print("  body[:1200]:", r.text[:1200])
        return r
    except Exception as ex:
        print(f"  EXCEPTION: {ex}")
        return None

token, region = register_device()

probe("explore search moana", "GET", f"{BASE}/explore/v1.0/search",
      params={"searchTerm": "moana"}, token=token)
probe("explore guide", "GET", f"{BASE}/explore/v1.0/guide", token=token)
probe("explore guide (region)", "GET", f"{BASE}/explore/v1.0/guide",
      params={"region": region}, token=token)
probe("explore hydration", "GET", f"{BASE}/explore/v1.0/hydration", token=token)
probe("explore feed", "GET", f"{BASE}/explore/v1.0/feed", token=token)
probe("explore page", "GET", f"{BASE}/explore/v1.0/page", token=token)
