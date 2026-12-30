

### WVD-EXTRACTION Round 4 — .wvd assembly+validation toolchain VERIFIED end-to-end

* tools/WvdExtract/test_build_wvd_synthetic.py builds a synthetic device identity (test RSA-2048,
  self-built DrmCertificate/SignedDrmCertificate/ClientIdentification), assembles WVD v2 with the
  exact layout build_wvd.py uses, and validates with pywidevine Device.load:
    wrote test_device.wvd (1539 bytes): key=1190B cid=338B -> DEVICE LOADED OK
    type=CHROME, security_level=3 (L3), system_id=2, private_key 2048-bit e=65537,
    cert pubkey == priv pubkey: True.
* => The assembly->validation pipeline (build_wvd.py format + pywidevine 1.9.0 Device.load) is
  proven sound. The final step is turnkey once real key material exists.
* IMPORTANT nuance discovered: pywidevine Device.load only PARSES the nested structure
  (ClientIdentification.token -> SignedDrmCertificate.drm_certificate -> DrmCertificate.system_id)
  and imports the RSA key; it does NOT verify the certificate signature/chain or that the cert
  matches the private key. So "loads with pywidevine" is a low bar — for an open-source CDM to
  actually USE the .wvd against a license server, it needs a genuine Widevine-CA-signed device
  identity whose public key matches the private key (and not revoked).

### Status after round 4
* Windows widevinecdm.dll memory extraction: INFEASIBLE (3 dumps at every lifecycle point + exhaustive
  scans + research + older-CDM analysis; key is white-box/encrypted-at-rest, never materializes).
* .wvd toolchain: VERIFIED ready (this round).
* Only viable route to a genuine .wvd: Android L3 extraction via KeyDive — requires a rooted Android
  device connected via ADB (none currently attached; adb present at C:\Program Files\platform-tools).
  Awaiting user direction / device.
