#!/usr/bin/env python3
"""Download DSS prod.json and print services summary + content endpoint list."""
import json, re
import requests

url = ("https://client-sdk-configs.bamgrid.com/bam-sdk/v7.0/"
       "disney-svod-3d9324fc/android/v27.0.0/google/handset/prod.json")
r = requests.get(url, timeout=40)
doc = r.json()
with open(r"C:\Users\ejtagle\AppData\Local\Temp\dss_prod.json", "wb") as f:
    f.write(r.content)
print(f"HTTP {r.status_code} len={len(r.content)} saved to %TEMP%\\dss_prod.json")
print("commonValues:", json.dumps(doc.get("commonValues"), indent=1)[:2000])
print("\nservices:", list(doc.get("services", {}).keys()))
for name, svc in doc.get("services", {}).items():
    client = svc.get("client", {})
    print(f"\n== service {name}: baseUrl={client.get('baseUrl')}")
    for ep_name, ep in client.get("endpoints", {}).items():
        print(f"   {ep_name}: {ep.get('href')}  method={ep.get('method', 'GET')}")

# Find any version hints (5.1 / apiVersion defaults)
for m in sorted(set(re.findall(r'version[^\"]*?\"?\s*[:=]\s*\"?([0-9]+\.[0-9]+)', json.dumps(doc)))):
    print("version hint:", m)
