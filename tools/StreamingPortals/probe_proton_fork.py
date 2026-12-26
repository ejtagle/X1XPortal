#!/usr/bin/env python3
"""Inspect the raw Proton fork-start response fields."""
import requests

headers = {
    "x-pm-appversion": "android_tv-vpn@5.22.38.0+apk",
    "x-pm-apiversion": "4",
    "User-Agent": "ProtonVPN/5.22.38.0 (Android 13; Google Pixel 7)",
    "Accept": "application/json",
}
r = requests.get("https://api.protonvpn.ch/auth/v4/sessions/forks", headers=headers, timeout=30)
print(f"HTTP {r.status_code}")
print(r.text[:1200])
