#!/usr/bin/env python3
"""Check if Tudum page embeds synopsis/description JSON for a card title."""
import re, json
html = open(r"C:\Users\ejtagle\AppData\Local\Temp\tudum.html", encoding="utf-8").read()
title = "Guarding Stars"
idxs = [m.start() for m in re.finditer(re.escape(title), html)]
print(f"'{title}' occurrences: {len(idxs)}")
for i in idxs[:6]:
    print(f"\n--- @{i} ---")
    print(html[max(0, i - 200):i + 500].replace("\n", " ")[:720])

# Look for embedded JSON script with 'synopsis'/'summary' keys anywhere
print("\n'__NEXT_DATA__' present:", "__NEXT_DATA__" in html)
for key in ('"synopsis"', '"summary"', '"description"', '"overview"', '"tagline"'):
    print(f"{key}: {html.count(key)} occurrences")
    m = re.search(re.escape(key) + r'[^,]{0,120}', html)
    if m:
        print("   sample:", html[m.start():m.start()+160].replace("\n", " "))
