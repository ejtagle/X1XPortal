#!/usr/bin/env python3
"""Probe Disney connection-pairing endpoints anonymously."""
import requests

HEADERS = {"User-Agent": "okhttp/4.12.0", "Accept": "application/json",
           "X-BAMSDK-Client-ID": "disney-svod-3d9324fc",
           "X-BAMSDK-Platform": "android/google/handset",
           "X-BAMSDK-Version": "27.0.0",
           "X-Application-Version": "26.22.0",
           "X-DSS-Edge-Accept": "vnd.dss.edge+json; version=2"}

for region, path in [("us-east-one", "c800b6"), ("us-east-two", "5d3054"),
                     ("us-west-two", "66990c"), ("eu-west-one", "dfcc3f")]:
    url = f"https://disney.connections.edge.bamgrid.com/{path}/connection-pairing"
    print(f"\n=== {region} {url} ===")
    for method, kwargs in [("POST", {"json": {}}), ("GET", {})]:
        try:
            r = requests.request(method, url, headers=HEADERS, timeout=30, **kwargs)
            print(f"  {method}: HTTP {r.status_code} len={len(r.content)} body[:300]={r.text[:300]!r}")
        except Exception as ex:
            print(f"  {method}: EXCEPTION {ex}")
