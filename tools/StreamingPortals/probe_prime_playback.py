#!/usr/bin/env python3
"""Anonymous probes of Prime playback endpoints (expect 401/403, confirming host+path)."""
import requests

HEADERS = {"User-Agent": "Dalvik/2.1.0 (Linux; U; Android 9; WV_ELPTK514KT22_541264 Build/PPR1.180610.011)",
           "Accept-Language": "en-US", "Content-Type": "application/json"}
TITLE_ID = "0NEODYV79KEA72DPFZHSVVIR0N"  # Dune
DEVICE_TYPE = "A2SNKIF736WF4T"

def probe(label, method, url, params=None, json_body=None):
    print(f"\n=== {label} ===")
    print(f"  {method} {url} params={params}")
    try:
        r = requests.request(method, url, params=params, json=json_body, headers=HEADERS, timeout=30)
        print(f"  HTTP {r.status_code} len={len(r.content)} ct={r.headers.get('content-type')}")
        print(f"  body[:300]: {r.text[:300]!r}")
    except Exception as ex:
        print(f"  EXCEPTION: {ex}")

probe("profileSelection (no auth)", "GET",
      "https://atv-ps.amazon.com/lrcedge/getDataByJavaTransform/v1/lr/profiles/profileSelection",
      params={"deviceTypeID": DEVICE_TYPE, "deviceID": "test-device-id"})

probe("detailsPageATF (no auth)", "GET",
      "https://atv-ps.amazon.com/lrcedge/getDataByJavaTransform/v1/lr/detailsPage/detailsPageATF",
      params={"itemId": TITLE_ID, "presentationScheme": "android-tv-react",
              "deviceTypeID": DEVICE_TYPE, "deviceID": "test-device-id",
              "roles": "playback-envelope-supported"})

probe("GetVodPlaybackResources (no auth)", "POST",
      "https://atv-ps.amazon.com/playback/prs/GetVodPlaybackResources",
      params={"deviceID": "test-device-id", "deviceTypeID": DEVICE_TYPE,
              "gascEnabled": "false", "marketplaceID": "ATVPDKIKX0DER",
              "uxLocale": "en_EN", "firmware": "1", "titleId": TITLE_ID},
      json_body={"globalParameters": {"deviceCapabilityFamily": "AndroidPlayer"}})

probe("auth/token (no auth)", "POST", "https://api.amazon.com/auth/token",
      json_body={"actor_id": "default", "app_name": "AIV",
                 "requested_token_type": "actor_access_token",
                 "source_token_type": "refresh_token",
                 "source_device_tokens": []})
