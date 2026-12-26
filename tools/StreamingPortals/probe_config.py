#!/usr/bin/env python3
"""Fetch DSS SDK prod.json config and print the explore/content service definitions."""
import json
import requests

url = ("https://client-sdk-configs.bamgrid.com/bam-sdk/v7.0/"
       "disney-svod-3d9324fc/android/v27.0.0/google/handset/prod.json")
r = requests.get(url, timeout=40)
print(f"HTTP {r.status_code} len={len(r.content)}")
doc = r.json()

def walk(obj, path=""):
    if isinstance(obj, dict):
        for k, v in obj.items():
            walk(v, path + "/" + k)
    elif isinstance(obj, list):
        for i, v in enumerate(obj):
            walk(v, f"{path}[{i}]")
    else:
        s = str(obj)
        if any(t in s.lower() for t in ("explore", "guide", "search", "hydration", "feed", "page", "graphql", "content")):
            print(f"{path} = {s[:300]}")

# Print top-level keys first
print("top-level keys:", list(doc.keys()))
walk(doc)
