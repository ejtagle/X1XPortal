#!/usr/bin/env python3
"""Probe Tudum Top-10 page: title ids, card links, extra metadata."""
import re
import requests

HEADERS = {"User-Agent": ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                          "(KHTML, like Gecko) Chrome/122.0 Safari/537.36"),
           "Accept-Language": "en-US,en;q=0.9"}
r = requests.get("https://www.netflix.com/tudum/top10", headers=HEADERS, timeout=40)
print(f"HTTP {r.status_code} len={len(r.content)}")
html = r.text
with open(r"C:\Users\ejtagle\AppData\Local\Temp\tudum.html", "w", encoding="utf-8") as f:
    f.write(html)

print("'/title/8...' occurrences:", len(re.findall(r'/title/8\d{7}', html)))
print("href samples:", re.findall(r'href="([^"]*top10[^"]*)"', html)[:6])
print("ld+json blocks:", len(re.findall(r'application/ld\+json', html)))

# Look at one card region around the first #top10-num-1
idx = html.find("#top10-num-1")
print(f"\n--- around first #top10-num-1 ({idx}) ---")
print(html[idx:idx+2600])

# Check for synopsis/description-ish text near cards
print("\n--- 'synopsis' / 'description' occurrences:", html.count("synopsis"), html.count("description"))
print("--- year-like '20\\d\\d' near first card ---")
for m in re.finditer(r'20\d\d', html[idx:idx+4000]):
    print("   ", html[max(0, idx+m.start()-60):idx+m.start()+60].replace("\n", " "))
    break
