#!/usr/bin/env python3
"""Probe Prime Video public live TV surfaces."""
import re
import requests

HEADERS = {"User-Agent": ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
                          "(KHTML, like Gecko) Chrome/122.0 Safari/537.36"),
           "Accept-Language": "en-US,en;q=0.9"}

for url in ("https://www.primevideo.com/live-tv", "https://www.primevideo.com/gp/video/live",
            "https://www.primevideo.com/live", "https://www.primevideo.com/search/ref=atv_nb_sr?phrase=live",
            "https://www.primevideo.com/search/ref=atv_nb_sr?phrase=news"):
    try:
        r = requests.get(url, headers=HEADERS, timeout=40)
        print(f"\n=== {url} -> HTTP {r.status_code} len={len(r.content)} ===")
        cards = re.findall(r'<article\b.*?</article>', r.text, re.S)
        print(f"  article cards: {len(cards)}")
        for c in cards[:6]:
            title = re.search(r'data-card-title="([^"]*)"', c)
            etype = re.search(r'data-card-entity-type="([^"]*)"', c)
            href = re.search(r'href="(/detail/[^?\"#]+|/live/[^?\"#]+)', c)
            print(f"    {title.group(1) if title else '?'} | {etype.group(1) if etype else '?'} | {href.group(1) if href else '?'}")
        # Any 'live' entity types anywhere?
        types = sorted(set(re.findall(r'data-card-entity-type="([^"]*)"', r.text)))
        print(f"  entity types on page: {types}")
        # Look for live channel names in JSON
        for pat in (r'"liveChannel[^"]*"', r'"channelName"\s*:\s*"([^"]+)"'):
            hits = re.findall(pat, r.text)[:5]
            if hits: print(f"  pattern {pat}: {hits}")
    except Exception as ex:
        print(f"\n=== {url} EXCEPTION: {ex}")
