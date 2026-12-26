#!/usr/bin/env python3
"""Inspect runtime occurrences around parentTitle on a movie detail page."""
import re, requests

HEADERS = {"User-Agent": ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                          "(KHTML, like Gecko) Chrome/122.0 Safari/537.36"),
           "Accept-Language": "en-US,en;q=0.9"}
r = requests.get("https://www.primevideo.com/detail/0NEODYV79KEA72DPFZHSVVIR0N",
                 headers=HEADERS, timeout=40)
print(f"HTTP {r.status_code} len={len(r.content)}")
html = r.text
pt = html.find('"parentTitle"')
print(f"parentTitle at {pt}: {html[pt:pt+120]!r}")
for key in ('"runtime"', '"duration"'):
    idxs = [m.start() for m in re.finditer(re.escape(key), html)][:6]
    print(f"{key}: relative offsets {[i - pt for i in idxs]}")
    for i in idxs[:3]:
        print(f"    @{i-pt:+d}: {html[i:i+40]!r}")
print("\n--- around parentTitle ---")
print(html[max(0, pt - 300):pt + 300])
