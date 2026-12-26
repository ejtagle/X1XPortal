#!/usr/bin/env python3
"""Probe Prime Video public search + detail pages for enrichable fields."""
import json, re
from html import unescape
import requests

UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/122.0 Safari/537.36")
HEADERS = {"User-Agent": UA, "Accept-Language": "en-US,en;q=0.9"}

s = requests.Session()
r = s.get("https://www.primevideo.com/search/ref=atv_nb_sr?phrase=reacher",
          headers=HEADERS, timeout=40)
print(f"search: HTTP {r.status_code} len={len(r.content)}")
m = re.search(r'href="/detail/([^?\"#]+)', r.text)
print(f"first detail id: {m.group(1) if m else None}")
if not m:
    print(r.text[:1000]); raise SystemExit(1)
title_id = m.group(1)

r = s.get(f"https://www.primevideo.com/detail/{title_id}", headers=HEADERS, timeout=40)
print(f"\ndetail: HTTP {r.status_code} len={len(r.content)}")
html = r.text
with open(r"C:\Users\ejtagle\AppData\Local\Temp\prime_detail.html", "w", encoding="utf-8") as f:
    f.write(html)

# JSON-LD blocks
for i, ld in enumerate(re.findall(r'<script[^>]+type="application/ld\+json"[^>]*>(.*?)</script>', html, re.S)):
    print(f"\n=== JSON-LD [{i}] ({len(ld)} bytes) ===")
    print(ld[:2500])

# Look for embedded runtime / genre / cast markers
for pat in (r'"runtime"\s*:\s*"?([^",}]+)', r'"duration"\s*:\s*"?([^",}]+)',
            r'"genres?"\s*:\s*(\[[^\]]*\]|"[^"]*")', r'"cast"\s*:\s*(\[[^\]]*\])',
            r'"synopsis"\s*:\s*"([^"]{20,300})"', r'"description"\s*:\s*"([^"]{20,300})"',
            r'"releaseYear"\s*:\s*(\d{4})', r'"year"\s*:\s*(\d{4})'):
    print(f"\n-- pattern {pat} --")
    for mm in re.finditer(pat, html):
        print("   ", unescape(mm.group(0))[:220])
        # limit noise
    # (printed all matches; may be many)
