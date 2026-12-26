#!/usr/bin/env python3
"""Probe Dmc*Bundle endpoints + homepage stitchDocument for live cards."""
import json, re, time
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

def get_with_retry(url, token, tries=3):
    for attempt in range(1, tries + 1):
        r = requests.get(url, headers=headers(token), timeout=40)
        print(f"  attempt {attempt}: HTTP {r.status_code} len={len(r.content)}")
        if r.ok: return r
        time.sleep(3 * attempt)
    return r

token, region = register_device()
print(f"token ok, region={region}")

def content_url(resource, id_param, id_value, version="6.0"):
    return (f"{CONTENT}/svc/content/{resource}/version/{version}/region/{region}/"
            f"audience/k-false,l-true/maturity/1850/language/en-US/{id_param}/{id_value}")

# Known ids from the moana search
movie_family = "70GoJHflgHH9"      # family.encodedFamilyId
series_encoded = "1xy9TAOQ0M3r"    # encodedSeriesId

for label, url in [
    ("DmcVideoBundle/encodedFamilyId", content_url("DmcVideoBundle", "encodedFamilyId", movie_family)),
    ("DmcVideoMeta/encodedFamilyId", content_url("DmcVideoMeta", "encodedFamilyId", movie_family)),
    ("DmcSeriesBundle/encodedSeriesId", content_url("DmcSeriesBundle", "encodedSeriesId", series_encoded)),
    ("DmcSeriesMeta/encodedSeriesId", content_url("DmcSeriesMeta", "encodedSeriesId", series_encoded)),
    ("DmcSeries/encodedSeriesId", content_url("DmcSeries", "encodedSeriesId", series_encoded)),
    ("getPage entity v6.0 (encodedFamilyId)", content_url("Page", "entity", "entity-" + movie_family)),
]:
    print(f"\n{label}:")
    r = get_with_retry(url, token)
    print(f"  body[:400]: {r.text[:400]}")
    if r.ok and len(r.content) > 11:
        with open(rf"C:\Users\ejtagle\AppData\Local\Temp\{label.split('/')[0]}_{label.split('/')[1][:12]}.json", "wb") as f:
            f.write(r.content)

# Homepage stitchDocument: look for live/channel-ish cards
print("\n=== homepage stitchDocument scan ===")
r = requests.get("https://www.disneyplus.com/", headers={"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/122.0 Safari/537.36"}, timeout=40)
print(f"homepage: HTTP {r.status_code} len={len(r.content)}")
m = re.search(r'<script id="__NEXT_DATA__"[^>]*>(.*?)</script>', r.text, re.S)
doc = json.loads(m.group(1))
stitch = doc["props"]["pageProps"]["stitchDocument"]

def walk(obj, path=""):
    if isinstance(obj, dict):
        t = obj.get("_type") or obj.get("type")
        if t and any(k in str(t).lower() for k in ("live", "channel", "linear")):
            print(f"  LIVE-ish node at {path}: _type={t} keys={sorted(obj.keys())[:12]}")
            if "title" in obj: print(f"      title={json.dumps(obj['title'])[:200]}")
            if "url" in obj: print(f"      url={obj['url']}")
        for k, v in obj.items():
            walk(v, path + "/" + k)
    elif isinstance(obj, list):
        for i, v in enumerate(obj[:40]):
            walk(v, f"{path}[{i}]")
walk(stitch)
print("stitch top keys:", list(stitch.keys())[:20])
# Count card-like entries with urls
urls = re.findall(r'"/browse/([^"]+)"', json.dumps(stitch))
print(f"/browse/ urls in stitch: {len(urls)} unique={len(set(urls))}")
print("sample urls:", urls[:8])
