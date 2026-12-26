#!/usr/bin/env python3
"""Check proximity of first field occurrences to parentTitle in saved Prime detail HTML."""
import re, json
from html import unescape

html = open(r"C:\Users\ejtagle\AppData\Local\Temp\prime_detail.html", encoding="utf-8").read()
pt = html.find('"parentTitle"')
print(f"parentTitle at {pt}: {html[pt:pt+80]!r}")

for key in ('"runtime"', '"duration"', '"genres"', '"cast"', '"synopsis"', '"releaseYear"',
            '"directors"', '"title"', '"parentTitle"', '"season"', '"episode"'):
    idxs = [m.start() for m in re.finditer(re.escape(key), html)][:4]
    print(f"{key}: first offsets {[i - pt for i in idxs]} (relative to parentTitle)")

# Print a window around the first "genres" to see its enclosing context
g = html.find('"genres"')
print(f"\n--- around first genres (offset {g - pt:+d}) ---")
print(html[max(0, g - 400):g + 500])

# Try to locate the JSON blob containing parentTitle: find nearest { ... } boundaries
# Heuristic: search backwards from parentTitle for the last ',"' key boundaries
print("\n--- around parentTitle ---")
print(html[max(0, pt - 600):pt + 400])
