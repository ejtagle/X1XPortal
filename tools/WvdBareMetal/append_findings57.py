# -*- coding: utf-8 -*-
note = """

### Round 166 (cont.) — Prime Video live search verified; Netflix search scope clarified

* PrimeTest (LIVE, no account): SearchAsync("reacher") -> 60 hits in 1.4 s; GetContentAsync
  for TV shows (Reacher S4, Neagley S1) returns title/author/description. PASS.
  -> Prime Video Search + content details work anonymously (complements the 21/21 fixtures).
* Netflix: SearchAsync exists but filters the public Tudum Top-10 feed by title — there is no
  public Netflix search API (netflix.com/search redirects to login); a fuller search would need
  authenticated MSL. Tudum feed + GetContentAsync verified live earlier (20 hits, movie+series).
* Coverage after round 166: Movies/Series/Search for Disney+ & Prime (live) and Netflix (Tudum);
  EPG/LiveTV via CanelaTV (37 ch + guide, anonymous); QR login via ProtonVPN (live); DRM field10=5.
  Remaining unverified: actual playback resolve on the 3 portals (needs an authenticated profile).
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
