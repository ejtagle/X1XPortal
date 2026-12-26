#!/usr/bin/env python3
"""Probe Netflix TV top10Video fields + Prime genre search card counts."""
import json, re
import requests

HEADERS = {"User-Agent": ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                          "(KHTML, like Gecko) Chrome/122.0 Safari/537.36"),
           "Accept-Language": "en-US,en;q=0.9"}

print("=== Netflix TV top10Video blocks ===")
r = requests.get("https://www.netflix.com/tudum/top10/tv", headers=HEADERS, timeout=40)
print(f"HTTP {r.status_code} len={len(r.content)}")
for m in re.finditer(r'"top10Video":\{([^}]*)\}', r.text):
    block = m.group(1)
    fields = {}
    for key in ("title", "videoId", "shortSynopsis", "runtimeSeconds", "releaseYear",
                "parentShow", "number", "maturityRating"):
        mm = re.search(rf'"{key}":(\d+|"[^"]*"|null|\{{[^}}]*\}})', block)
        fields[key] = mm.group(1)[:120] if mm else "(absent)"
    print(fields)

print("\n=== Prime genre search card counts ===")
for q in ("action", "comedy", "drama", "thriller", "documentary", "horror", "romance", "kids"):
    r = requests.get(f"https://www.primevideo.com/search/ref=atv_nb_sr?phrase={q}",
                     headers=HEADERS, timeout=40)
    cards = re.findall(r'<article\b.*?</article>', r.text, re.S)
    types = {}
    for c in cards:
        tm = re.search(r'data-card-entity-type="([^"]*)"', c)
        if tm: types[tm.group(1)] = types.get(tm.group(1), 0) + 1
    print(f"  {q}: HTTP {r.status_code} len={len(r.content)} cards={len(cards)} types={types}")
