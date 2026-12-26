#!/usr/bin/env python3
"""Dump image/videoArt structures for a DmcSeries hit vs a DmcVideo hit."""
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

def search(token, region, query):
    url = (f"{CONTENT}/svc/search/DisneySearch/version/5.1/region/{region}/"
           f"audience/k-false,l-true/maturity/1850/language/en-US/query/{requests.utils.quote(query)}")
    for attempt in range(1, 5):
        r = requests.get(url, headers=headers(token), timeout=40)
        print(f"  search '{query}' attempt {attempt}: HTTP {r.status_code}")
        if r.ok: return r.json().get("data", {}).get("disneysearch", {}).get("hits", [])
        time.sleep(3 * attempt)
    return []

def show(hit, label):
    print(f"\n=== {label}: {hit.get('contentId')} type={hit.get('type')} ===")
    print("image:", json.dumps(hit.get("image"))[:2000])
    print("videoArt:", json.dumps(hit.get("videoArt"))[:800])

token, region = register_device()
hits = search(token, region, "Loki")
for h in hits:
    hit = h.get("hit", {})
    if hit.get("type") == "DmcSeries":
        show(hit, "FIRST DmcSeries")
        break
for h in hits:
    hit = h.get("hit", {})
    if hit.get("type") == "DmcVideo" and hit.get("programType") == "movie":
        show(hit, "FIRST DmcVideo movie")
        break
