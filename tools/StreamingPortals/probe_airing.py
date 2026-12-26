#!/usr/bin/env python3
"""Probe getAiring / getAiringByAiringId with search-hit ids (anonymous)."""
import json, time
import requests

API_KEY = "ZGlzbmV5JmFuZHJvaWQmMS4wLjA.bkeb0m230uUhv8qrAXuNu39tbE_mD5EEhM_NAcohjyA"
CLIENT_ID = "disney-svod-3d9324fc"
BASE = "https://disney.api.edge.bamgrid.com"
CONTENT = "https://disney.content.edge.bamgrid.com"

def headers(token=None):
    h = {"X-BAMSDK-Client-ID": CLIENT_ID, "X-BAMSDK-Platform": "android/google/handset",
         "X-BAMSDK-Version": "27.0.0", "X-Application-Version": "26.22.0",
         "X-DSS-Edge-Accept": "vnd.dss.edge+json; version=2", "User-Agent": "okhttp/4.12.0"}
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

token, region = register_device()
print(f"token ok, region={region}")

def content_url(resource, id_param, id_value, version="6.0"):
    return (f"{CONTENT}/svc/content/{resource}/version/{version}/region/{region}/"
            f"audience/k-false,l-true/maturity/1850/language/en-US/{id_param}/{id_value}")

# Moana movie + a series hit id (c454df44 = DmcSeries from earlier probe)
for label, url in [
    ("getAiring dmcContentId=Moana", content_url("Airing", "dmcContentId", "42dc2dbf-331d-4665-8746-de2ac6d1f9a2")),
    ("getAiring dmcContentId=series", content_url("Airing", "dmcContentId", "c454df44-18b3-4110-9959-5a998d8e553f")),
    ("getAiring v5.1 Moana", content_url("Airing", "dmcContentId", "42dc2dbf-331d-4665-8746-de2ac6d1f9a2", version="5.1")),
]:
    print(f"\n{label}:")
    for attempt in range(1, 4):
        r = requests.get(url, headers=headers(token), timeout=40)
        print(f"  attempt {attempt}: HTTP {r.status_code} len={len(r.content)} body[:300]={r.text[:300]!r}")
        if r.ok and len(r.content) > 11:
            print("  body[:1500]:", json.dumps(r.json())[:1500])
            break
        time.sleep(2 * attempt)
