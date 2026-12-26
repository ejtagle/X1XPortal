#!/usr/bin/env python3
"""Probe DmcVideo with region=US vs AR, and with extra headers."""
import json, time
import requests

API_KEY = "ZGlzbmV5JmFuZHJvaWQmMS4wLjA.bkeb0m230uUhv8qrAXuNu39tbE_mD5EEhM_NAcohjyA"
CLIENT_ID = "disney-svod-3d9324fc"
BASE = "https://disney.api.edge.bamgrid.com"
CONTENT = "https://disney.content.edge.bamgrid.com"

def headers(token=None, extra=None):
    h = {"X-BAMSDK-Client-ID": CLIENT_ID, "X-BAMSDK-Platform": "android/google/handset",
         "X-BAMSDK-Version": "27.0.0", "X-Application-Version": "26.22.0",
         "X-DSS-Edge-Accept": "vnd.dss.edge+json; version=2", "User-Agent": "okhttp/4.12.0",
         "Accept": "application/json"}
    if token: h["Authorization"] = "Bearer " + token
    if extra: h.update(extra)
    return h

def register_device():
    payload = {"operationName": "registerDevice",
        "query": "mutation registerDevice($registerDevice: RegisterDeviceInput!) { registerDevice(registerDevice: $registerDevice) { __typename } }",
        "variables": {"registerDevice": {
            "applicationRuntime": "google", "deviceFamily": "android", "deviceLanguage": "en",
            "deviceProfile": "handset", "devicePlatformId": "android", "metadata": None,
            "attributes": {"brand": "google", "manufacturer": "Google", "model": "Pixel 7",
                           "modelNumber": "Pixel 7", "operatingSystem": "Android",
                           "operatingSystemVersion": "15", "browserName": None, "browserVersion": None,
                           "osDeviceIds": [], "preloadAttributes": {"isPreloaded": True}}}}}
    r = requests.post(BASE + "/graph/v1/device/graphql", json=payload,
                      headers=headers(API_KEY), timeout=40)
    r.raise_for_status()
    doc = r.json()
    return doc["extensions"]["sdk"]["token"]["accessToken"], doc["extensions"]["sdk"]["session"]["location"]["countryCode"]

token, region = register_device()
print(f"token ok, session region={region}")
cid = "42dc2dbf-331d-4665-8746-de2ac6d1f9a2"

def try_get(label, url, token, extra=None):
    for attempt in range(1, 4):
        r = requests.get(url, headers=headers(token, extra), timeout=40)
        print(f"  {label} attempt {attempt}: HTTP {r.status_code} len={len(r.content)} body[:200]={r.text[:200]!r}")
        if r.ok and len(r.content) > 11: return r
        time.sleep(2 * attempt)
    return r

for reg in ("AR", "US", "CA"):
    url = (f"{CONTENT}/svc/content/DmcVideo/version/6.0/region/{reg}/"
           f"audience/k-false,l-true/maturity/1850/language/en-US/contentId/{cid}")
    print(f"\nDmcVideo region={reg}:")
    try_get("dmc", url, token)

print("\nDmcVideo region=US with X-Content-Transaction-ID:")
url = (f"{CONTENT}/svc/content/DmcVideo/version/6.0/region/US/"
       f"audience/k-false,l-true/maturity/1850/language/en-US/contentId/{cid}")
try_get("dmc-tx", url, token, {"X-Content-Transaction-ID": "test-1234"})

print("\nDmcVideo v6.0 region=US, language en-US, no Accept header variant (use apiKey auth instead):")
r = requests.get(url, headers=headers(API_KEY), timeout=40)
print(f"  apiKey auth: HTTP {r.status_code} len={len(r.content)} body[:200]={r.text[:200]!r}")
