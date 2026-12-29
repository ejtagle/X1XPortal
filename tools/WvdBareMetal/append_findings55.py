# -*- coding: utf-8 -*-
note = """

### Rounds 162-165 — bare-metal VmpData file_name: wall hit; functional goal verified separately

* gmem2.py (no breakpoint, VM halted after KDONE): string-table objects at 0x1850d5940/980/a00 are
  populated (entries with sizes + pointers), but the heap VA 0x31500000 they reference is STILL
  unmapped (E14) even after the full flow -> that pointer is not a committed region; the actual wide
  name strings live elsewhere and the CDM never populates SignedBinaryInfo.file_name in our env.
* The gheap*.py breakpoint approach failed because 0x1802aa8ab (GetFinalPathNameByHandleW caller)
  only executes during VerifyCdmHost_0, long before KDONE; setting Z0 after the fact never re-hits.
* CONCLUSION: bare-metal field-10=5 is blocked on where the CDM sources the host-file names; not
  resolvable by the path APIs tried (HostFile.file_path unread, GetFinalPathName NT path accepted).

### Functional verification (the actual goal) — all key paths PASS

* ForgedCdmTest: TryCreate->ForgedWidevineCdm, Challenge 0804 -> 716 B -> Update -> 4267 B ->
  1645 B licence, **field 10 = 5**, UsableKeyIds=8, Decrypt(usable KID)->64 B changed=True,
  random KID rejected status=2. PASS. (native x1xwvforge.dll forged host; the DRM foundation works.)
* ProtonTest offline: 24/24 crypto checks PASS (Ed25519->X25519 vector, PEM shape, clamping,
  wg-quick config, QR payload).
* ProtonTest --qr (LIVE): StartQrLoginAsync -> DisplayCode/payload/instructions/loginId;
  PollQrLoginAsync -> Pending. PASS (QR login live).
* NetflixTest (LIVE, no account): GetRecommendedAsync -> 20 Tudum Top-10 hits in 2.2 s;
  GetContentAsync movie + series OK.
* DisneyTest (LIVE, anon DSS token): SearchAsync("moana") -> 15 hits; GetContentAsync movie+series OK.
* PrimeTest --fixtures: 21/21 parser checks PASS.
* Solution builds: dotnet build X1XPortalClient.csproj -c Release -> 0 warnings, 0 errors.
"""
open(r"G:\\workspace\\X1XPortal\\tools\\StreamingPortals\\FINDINGS.md", "a", encoding="utf-8").write(note)
print("ok")
