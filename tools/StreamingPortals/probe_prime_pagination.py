#!/usr/bin/env python3
"""Probe Prime search pagination params."""
import re
import requests

HEADERS = {"User-Agent": ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                          "(KHTML, like Gecko) Chrome/122.0 Safari/537.36"),
           "Accept-Language": "en-US,en;q=0.9"}

def count_cards(url):
    r = requests.get(url, headers=HEADERS, timeout=40)
    cards = re.findall(r'<article\b.*?</article>', r.text, re.S)
    ids = set(re.findall(r'href="/detail/([^?\"#]+)', r.text))
    return r.status_code, len(r.content), len(cards), len(ids)

base = "https://www.primevideo.com/search/ref=atv_nb_sr?phrase=reacher"
print("base:", count_cards(base))
for extra in ("&page=2", "&pageNum=2", "&start=40", "&ref_=atv_nb_sr_2"):
    print(f"{extra}:", count_cards(base + extra))
# Look for pagination markers in the base page
r = requests.get(base, headers=HEADERS, timeout=40)
for pat in (r'page=\d+', r'pagination', r'nextPage', r'"pageSize"', r'"totalResults"'):
    print(f"pattern {pat}: {re.findall(pat, r.text)[:5]}")
