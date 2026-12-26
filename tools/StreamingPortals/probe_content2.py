#!/usr/bin/env python3
"""Probe content endpoints with correct path order (id segment last)."""
import json, sys, time
import requests

API_KEY = "ZGlzbmV5JmFuZHJvaWQmMS4wLjA.bkeb0m230uUhv8qrAXuNu39tbE_mD5EEhM_NAcohjyA"
CLIENT_ID = "disney-svod-3d9324fc"
BASE = "https://disney.api.edge.bamgrid.com"
CONTENT = "https://disney.content.edge.bamgrid.com"

def headers(token=None):
    h = {"X-BAMSDK-Client-ID": CLIENT_ID, "X-BAMSDK-Platform": "android/google/handset",
         "X-BAMSDK-Version": "27.0.0", "X-Application-Version": "26.22.0",
         "X-DSS-Edge-Accept": "vnd.dss.edge+json; version=2", "User-Agent": "okhttp/4.12.0",
         "Accept": "application/json"}
    if token: h["Authorization"] = "Bearer " + token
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

def get_with_retry(url, token, tries=4):
    for attempt in range(1, tries + 1):
        r = requests.get(url, headers=headers(token), timeout=40)
        print(f"  attempt {attempt}: HTTP {r.status_code} len={len(r.content)}")
        if r.ok: return r
        time.sleep(3 * attempt)
    return r

token, region = register_device()
print(f"token ok, region={region}")

def content_url(resource, id_param, id_value, version):
    return (f"{CONTENT}/svc/content/{resource}/version/{version}/region/{region}/"
            f"audience/k-false,l-true/maturity/1850/language/en-US/{id_param}/{id_value}")

# Known ids from the moana search (first hit)
movie_content_id = "42dc2dbf-331d-4665-8746-de2ac6d1f9a2"
movie_media_id = "35c358e8-abe1-48a2-98d0-9cc976473bb3"
movie_encoded_family = "70GoJHflgHH9"
series_encoded = "1xy9TAOQ0M3r"

for version in ("6.0", "5.1"):
    print(f"\nDmcVideo/contentId v{version}:")
    r = get_with_retry(content_url("DmcVideo", "contentId", movie_content_id, version), token)
    if r.ok:
        d = r.json()
        print("  top keys:", sorted(d.keys()) if isinstance(d, dict) else type(d))
        print("  body[:3000]:", json.dumps(d)[:3000])
        with open(r"C:\Users\ejtagle\AppData\Local\Temp\dmcvideo.json", "wb") as f: f.write(r.content)
        break
    else:
        print("  body:", r.text[:300])

print(f"\nDmcVideoBundle/encodedFamilyId v6.0:")
r = get_with_retry(content_url("DmcVideoBundle", "encodedFamilyId", movie_encoded_family, "6.0"), token)
if r.ok:
    d = r.json()
    print("  top keys:", sorted(d.keys()) if isinstance(d, dict) else type(d))
    print("  body[:3000]:", json.dumps(d)[:3000])
    with open(r"C:\Users\ejtagle\AppData\Local\Temp\dmcvideobundle.json", "wb") as f: f.write(r.content)
else:
    print("  body:", r.text[:300])

print(f"\nDmcSeries/encodedSeriesId v6.0:")
r = get_with_retry(content_url("DmcSeries", "encodedSeriesId", series_encoded, "6.0"), token)
if r.ok:
    d = r.json()
    print("  top keys:", sorted(d.keys()) if isinstance(d, dict) else type(d))
    print("  body[:3000]:", json.dumps(d)[:3000])
    with open(r"C:\Users\ejtagle\AppData\Local\Temp\dmcseries.json", "wb") as f: f.write(r.content)
else:
    print("  body:", r.text[:300])

print(f"\nPage/entity v6.0:")
r = get_with_retry(content_url("Page", "entity", "entity-" + movie_content_id, "6.0"), token)
print(f"  body[:500]: {r.text[:500]}")
if r.ok and len(r.content) > 10:
    with open(r"C:\Users\ejtagle\AppData\Local\Temp\page_entity.json", "wb") as f: f.write(r.content)
