# -*- coding: utf-8 -*-
note = """

### Round 166 — EPG/LiveTV verified live via new tools\\CanelaTest (anonymous, no account)

* The three portals (Disney+/Prime/Netflix) are VOD-only (IPlayableContentProvider);
  EPG/LiveTV is implemented by dedicated IPTV providers: CanelaTV, CommunityIptv, Plex, PlutoTV.
* New tools\\CanelaTest harness (csproj + Program.cs) drives CanelaLiveProvider.GetChannelsAsync
  and CanelaEpgProvider.GetGuideAsync. Canela uses an anonymous login chain (platform token ->
  guest QPAT -> device JWT -> playback auth), no account needed.
* LIVE result: 37 live channels, all 37 with signed HLS DirectUrl; EPG guide 37 channels,
  all with program schedules (real titles + start/end). ALL CHECKS PASSED.
  -> The EPG/LiveTV feature of the portal goal is confirmed working end-to-end.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
