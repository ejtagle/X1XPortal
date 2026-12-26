#!/usr/bin/env python3
"""Dump a full getSiteSearch hit; search 'ESPN' for live-type hits."""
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
        print(f"  search '{query}' attempt {attempt}: HTTP {r.status_code} len={len(r.content)}")
        if r.ok: return r.json().get("data", {}).get("disneysearch", {}).get("hits", [])
        time.sleep(3 * attempt)
    return []

token, region = register_device()
print(f"token ok, region={region}")

hits = search(token, region, "moana")
hit = hits[0]["hit"]
print("\n=== full first hit, selected sub-objects ===")
for key in ("text", "meta", "mediaMetadata", "mediaConfig", "channel", "badging", "labels", "tags"):
    print(f"\n-- {key} --")
    print(json.dumps(hit.get(key), indent=1)[:1500])

# Grep the whole hit for synopsis/description-ish keys
def find_keys(obj, path=""):
    if isinstance(obj, dict):
        for k, v in obj.items():
            if any(t in k.lower() for t in ("synopsis", "description", "summary", "airing", "start", "end")):
                print(f"  KEY {path}/{k} = {json.dumps(v)[:200]}")
            find_keys(v, path + "/" + k)
    elif isinstance(obj, list):
        for i, v in enumerate(obj[:3]):
            find_keys(v, f"{path}[{i}]")
print("\n=== synopsis/description/airing keys in first hit ===")
find_keys(hit)

print("\n=== ESPN search ===")
espn = search(token, region, "ESPN")
for h in espn[:10]:
    hit = h.get("hit", {})
    print(f"  {hit.get('contentId')} type={hit.get('type')} programType={hit.get('programType')} channel={json.dumps(hit.get('channel'))[:200]}")
    print(f"    keys: {sorted(hit.keys())}")
