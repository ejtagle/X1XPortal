#!/usr/bin/env python3
"""Fetch one /browse/page-* URL from the homepage stitch and inspect its cards."""
import json, re
import requests

HEADERS = {"User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                          "(KHTML, like Gecko) Chrome/122.0 Safari/537.36",
           "Accept-Language": "en-US,en;q=0.9"}
r = requests.get("https://www.disneyplus.com/", headers=HEADERS, timeout=40)
print(f"homepage: HTTP {r.status_code} len={len(r.content)}")
m = re.search(r'<script id="__NEXT_DATA__"[^>]*>(.*?)</script>', r.text, re.S)
stitch = json.loads(m.group(1))["props"]["pageProps"]["stitchDocument"]
urls = sorted(set(re.findall(r'"/browse/([^"]+)"', json.dumps(stitch))))
print(f"{len(urls)} unique /browse/ urls")
pages = [u for u in urls if u.startswith("page-")]
entities = [u for u in urls if u.startswith("entity-")]
print(f"pages: {len(pages)}, entities: {len(entities)}")

# Inspect the first page-* URL: does its stitchDocument contain entity cards?
page_url = "https://www.disneyplus.com/browse/" + pages[0]
print(f"\nFetching {page_url} ...")
r = requests.get(page_url, headers=HEADERS, timeout=40)
print(f"HTTP {r.status_code} len={len(r.content)}")
m = re.search(r'<script id="__NEXT_DATA__"[^>]*>(.*?)</script>', r.text, re.S)
if not m:
    print("no __NEXT_DATA__"); raise SystemExit(0)
doc = json.loads(m.group(1))
pp = doc["props"]["pageProps"]
print("pageProps keys:", list(pp.keys()))
st = pp.get("stitchDocument")
if not st:
    print("no stitchDocument"); raise SystemExit(0)

# Count entity-like cards: objects with title + url starting /browse/entity-
found = []
def walk(obj):
    if isinstance(obj, dict):
        if isinstance(obj.get("title"), str) and isinstance(obj.get("url"), str) \
                and obj["url"].startswith("/browse/entity-"):
            found.append((obj["title"], obj["url"]))
        for v in obj.values(): walk(v)
    elif isinstance(obj, list):
        for v in obj: walk(v)
walk(st)
print(f"entity cards on page: {len(found)}")
for t, u in found[:12]:
    print(f"  {t} -> {u}")
