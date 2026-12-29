# -*- coding: utf-8 -*-
note = """

### Round 167 — EPG/LiveTV verified on a second provider (PlutoTV) via new tools\\PlutoTest

* New tools\\PlutoTest harness drives PlutoTvLiveProvider.GetChannelsAsync + PlutoEpgProvider.
  Pluto's live session token is issued anonymously by boot.pluto.tv/v4/start (GUID clientId, web
  params); its EPG comes from the public community XMLTV feed i.mjh.nz/PlutoTV/all.xml.gz.
* LIVE result: **197 live channels, all 197 with stitcher HLS DirectUrl**; **EPG guide 2717
  channels, 2716 with program schedules** (real titles: Total Recall, Terminator 2, Indiana
  Jones...). ALL CHECKS PASSED.
* -> EPG/LiveTV is confirmed provider-agnostic (Canela 37ch + Pluto 197ch/2717-guide), not a
  one-off. Pluto also ships PlutoQrLogin (Android TV activation-code QR) as an extra QR-login path.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
