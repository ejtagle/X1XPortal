# -*- coding: utf-8 -*-
note = """

### Round 168 (cont.) — credential-free DRM-VOD integration is not exercisable; limit reached

* Surveyed every anonymously-playable provider for a Widevine-loopback VOD path:
  - Pluto/Plex/Canela: signed/clear stitcher HLS, no Widevine (StartPlaybackAsync hands URLs).
  - MercadoPlay: the ONLY provider with the full loopback DRM code (MercadoPlayDashCdm: resolve ->
    Widevine CDM decrypt CENC segments -> clear synthesized manifest on a loopback port), BUT its
    catalog API returns sources hls/dash = "N/A" + a DRM_TODAY block for full content; only the
    trailer/preview HLS (trailer-mpkg-mms-01-vod.play.mlstatic.com) is clear + anonymous. So the
    DRM loopback cannot be driven on real protected content without credentials.
  - Disney+/Prime/Netflix: subscription services; playback resolve needs an authenticated profile.
* => The two halves of the shared "widevine + HLS" stack are each proven on real content
  (ForgedCdmTest = Widevine challenge/licence/decrypt; LivePlaybackTest = fetchable HLS masters),
  and the integration code exists (MercadoPlayDashCdm). Combining them on one DRM-protected title
  fundamentally requires user credentials, which are not available in this environment.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
