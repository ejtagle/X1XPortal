#!/usr/bin/env python3
"""Probe getDmcVideo / getDmcSeries (v6.0) using ids from a retried getSiteSearch."""
import json, sys, time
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

def get_with_retry(url, token, tries=4):
    for attempt in range(1, tries + 1):
        r = requests.get(url, headers=headers(token), timeout=40)
        print(f"  attempt {attempt}: HTTP {r.status_code} len={len(r.content)}")
        if r.ok: return r
        time.sleep(3 * attempt)
    return r

token, region = register_device()
print(f"token ok, region={region}")

search_url = (f"{CONTENT}/svc/search/DisneySearch/version/5.1/region/{region}/"
              f"audience/k-false,l-true/maturity/1850/language/en-US/query/moana")
print("getSiteSearch:")
r = get_with_retry(search_url, token)
if not r.ok:
    print("search failed, aborting"); sys.exit(1)
doc = r.json()
hits = doc.get("data", {}).get("disneysearch", {}).get("hits", [])
print(f"{len(hits)} hits")
movie = series = None
for h in hits:
    hit = h.get("hit", {})
    print(f"  {hit.get('contentId')} type={hit.get('programType')} keys={sorted(hit.keys())}")
    if hit.get("programType") == "movie" and not movie: movie = hit
    if hit.get("programType") == "series" and not series: series = hit

def content_get(path, version):
    url = (f"{CONTENT}/svc/content/{path}/version/{version}/region/{region}/"
           f"audience/k-false,l-true/maturity/1850/language/en-US")
    print(f"{path} v{version}:")
    r = get_with_retry(url, token)
    return r

if movie:
    print(f"\nMovie: {movie.get('contentId')}")
    for version in ("6.0", "5.1"):
        r = content_get(f"DmcVideo/contentId/{movie['contentId']}", version)
        if r.ok:
            d = r.json()
            print("  top keys:", sorted(d.keys()) if isinstance(d, dict) else type(d))
            print("  body[:3000]:", json.dumps(d)[:3000])
            with open(r"C:\Users\ejtagle\AppData\Local\Temp\dmcvideo.json", "wb") as f:
                f.write(r.content)
            break
        else:
            print("  body:", r.text[:300])

if series:
    print(f"\nSeries hit fields: { {k: series.get(k) for k in ('contentId','encodedSeriesId','seriesId','familyId','encodedFamilyId')} }")
    for key in ("encodedSeriesId", "contentId", "seriesId"):
        sid = series.get(key)
        if not sid: continue
        r = content_get(f"DmcSeries/encodedSeriesId/{sid}", "6.0")
        if r.ok:
            d = r.json()
            print("  top keys:", sorted(d.keys()) if isinstance(d, dict) else type(d))
            print("  body[:3000]:", json.dumps(d)[:3000])
            with open(r"C:\Users\ejtagle\AppData\Local\Temp\dmcseries.json", "wb") as f:
                f.write(r.content)
            break
        else:
            print(f"  body: {r.text[:300]}")
