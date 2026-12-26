#!/usr/bin/env python3
"""Inspect the TV Top-10 table rows (runtime presence)."""
import re
import requests

HEADERS = {"User-Agent": ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                          "(KHTML, like Gecko) Chrome/122.0 Safari/537.36"),
           "Accept-Language": "en-US,en;q=0.9"}
r = requests.get("https://www.netflix.com/tudum/top10/tv", headers=HEADERS, timeout=40)
print(f"HTTP {r.status_code} len={len(r.content)}")
rows = re.findall(r'<tr[^>]*>(.*?)</tr>', r.text, re.S)
print(f"{len(rows)} <tr> rows")
for row in rows[:12]:
    title_m = re.search(r'<button>([^<]+)</button>', row)
    rt_m = re.search(r'data-uia="top10-table-row-runtime"[^>]*>([^<]+)<', row)
    print(f"  title={title_m.group(1) if title_m else '?'} runtime={rt_m.group(1) if rt_m else '-'}")
    if not rt_m:
        # Show the row's data-uia cells to see what exists instead
        print(f"    cells: {re.findall(r'data-uia=\"(top10-table-row-[^\"]+)\"[^>]*>([^<]{0,30})<', row)}")
