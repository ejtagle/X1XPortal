#!/usr/bin/env python3
"""Inspect one getSiteSearch hit in detail; probe DmcSeries + getPage id forms."""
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

url = (f"{CONTENT}/svc/search/DisneySearch/version/5.1/region/{region}/"
       f"audience/k-false,l-true/maturity/1850/language/en-US/query/moana")
print("getSiteSearch:"); r = get_with_retry(url, token)
hits = r.json().get("data", {}).get("disneysearch", {}).get("hits", [])
movie = hits[0]["hit"]
print("\n=== first hit (movie) detail ===")
for k in ("contentId", "mediaId", "programId", "encodedSeriesId", "seriesId", "seasonId",
          "encodedChildOf", "encodedParentOf", "runtimeMillis", "programType", "type", "seriesType"):
    print(f"  {k} = {movie.get(k)}")
print("  family =", json.dumps(movie.get("family"))[:600])
print("  text =", json.dumps(movie.get("text"))[:1200])
print("  mediaMetadata =", json.dumps(movie.get("mediaMetadata"))[:1200])
print("  currentAvailability =", json.dumps(movie.get("currentAvailability"))[:600])
print("  distributionContext =", json.dumps(movie.get("distributionContext"))[:400])

series_hit = next((h["hit"] for h in hits if h["hit"].get("encodedSeriesId") and not h["hit"].get("runtimeMillis")), None)
print(f"\nseries-like hit: {series_hit and series_hit.get('contentId')} encodedSeriesId={series_hit and series_hit.get('encodedSeriesId')} seriesId={series_hit and series_hit.get('seriesId')}")

def content_get(path, version="6.0"):
    u = (f"{CONTENT}/svc/content/{path}/version/{version}/region/{region}/"
         f"audience/k-false,l-true/maturity/1850/language/en-US")
    print(f"\n{path} v{version}:"); rr = get_with_retry(u, token)
    return rr

if series_hit:
    for sid_key in ("encodedSeriesId", "seriesId", "contentId"):
        sid = series_hit.get(sid_key)
        if not sid: continue
        rr = content_get(f"DmcSeries/encodedSeriesId/{sid}")
        if rr.ok:
            d = rr.json()
            print("  top keys:", sorted(d.keys()) if isinstance(d, dict) else type(d))
            print("  body[:2500]:", json.dumps(d)[:2500])
            with open(r"C:\Users\ejtagle\AppData\Local\Temp\dmcseries.json", "wb") as f: f.write(rr.content)
            break
        else:
            print(f"  body: {rr.text[:200]}")

# getPage with several refId forms for the movie
for ref_type, ref_id in [("entity", "entity-" + movie["contentId"]),
                         ("contentId", movie["contentId"]),
                         ("mediaId", movie.get("mediaId") or ""),
                         ("deeplinkId", movie["contentId"])]:
    if not ref_id: continue
    rr = content_get(f"Page/{ref_type}/{ref_id}")
    print(f"  body[:500]: {rr.text[:500]}")
    if rr.ok and len(rr.content) > 10:
        with open(rf"C:\Users\ejtagle\AppData\Local\Temp\page_{ref_type}.json", "wb") as f: f.write(rr.content)
        break
