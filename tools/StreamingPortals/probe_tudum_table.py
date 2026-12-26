#!/usr/bin/env python3
"""Inspect the Tudum top10 table rows (title + runtime) in the saved page."""
import re

html = open(r"C:\Users\ejtagle\AppData\Local\Temp\tudum.html", encoding="utf-8").read()
rows = re.findall(r'<tr[^>]*>(.*?)</tr>', html, re.S)
print(f"{len(rows)} <tr> rows")
for r in rows[:12]:
    title_m = re.search(r'<button>([^<]+)</button>', r)
    runtime_m = re.search(r'data-uia="top10-table-row-runtime"[^>]*>([^<]+)<', r)
    weeks_m = re.search(r'data-uia="top10-table-row-weeks"[^>]*>([^<]+)<', r)
    views_m = re.search(r'data-uia="top10-table-row-views"[^>]*>([^<]+)<', r)
    hours_m = re.search(r'data-uia="top10-table-row-hours"[^>]*>([^<]+)<', r)
    print(f"  title={title_m.group(1) if title_m else '?'} runtime={runtime_m.group(1) if runtime_m else '-'} "
          f"weeks={weeks_m.group(1) if weeks_m else '-'} views={views_m.group(1) if views_m else '-'} hours={hours_m.group(1) if hours_m else '-'}")
