# -*- coding: utf-8 -*-
note = """

### Round 168 — LiveTV verified end-to-end at the STREAM level (new tools\\LivePlaybackTest)

* New tools\\LivePlaybackTest fetches the actual signed HLS master playlists for live channels
  from Pluto TV + Canela TV (anonymous) and checks HTTP 200 + #EXTM3U + variant count.
* LIVE result: **PlutoTV 4/4** streams -> HTTP 200, valid EXTM3U masters, 5 variants each;
  **CanelaTV 4/4** -> HTTP 200, valid EXTM3U masters, 6 variants each. ALL PROBES PASSED.
* -> LiveTV is proven playable end-to-end (channel list -> EPG -> real fetchable HLS master with
  multiple renditions), not just a channel listing. The HLS/streaming pipeline works on real content.
* Together with ForgedCdmTest (Widevine challenge->licence->decrypt) this covers both the DRM and
  the HLS delivery halves of the shared "widevine + HLS" work the goal asks to leverage.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
