

### WVD-EXTRACTION Round 2 (cont.) — corrected capture at privacy-challenge signing: STILL no key

* Ran the FULL flow with mailbox.py driving proxy.widevine.com: round0 0804 -> 716B service cert
  (serial 1705b917) -> UpdateSession -> CDM generated the 4268B PRIVACY challenge (SignedMessage
  type=1, device-key signed) -> OnSessionMessage len=0x10ac -> capture_key.py dumped memdump_priv.bin
  (528MB) immediately after signing. Artifacts: challenge_r1.bin=4268, license_r0.bin=716,
  license_r1.bin=1645. Flow verified complete (UpdateSession returned 0).
* find_rsa_in_dump.py memdump_priv.bin -> TOTAL valid RSA private keys: 0. e=65537 contexts are
  x86-code coincidences. So even at the exact post-signing moment, NO plaintext/DER/raw device key.

### Synthesis (rounds 44 + R1 + R2) — Windows Chrome CDM memory extraction is a dead end
* Three independent dumps (round-44 in-process post-flow; R1 post-0804; R2 post-privacy-signing)
  and exhaustive scans (DER, raw limbs, e=65537, signature oracle, entropy clusters) ALL find no
  extractable device private key or plaintext client_id.
* Research corroborates: the Device RSA keypair is provisioned via certificate provisioning and
  stored re-encrypted with a device-unique 128-bit AES key ("these keys never leave the CDM")
  (PATAT thesis sec 5.3; SPW 2022 "Exploring Widevine for Fun and Profit": OEMCrypto_RewrapDeviceRS&Key,
  OEMCrypto_LoadDeviceRSAKey). widevinecdm.dll .rdata (14.9MB) is H=7.975 (encrypted at rest).
* => The key is white-box / protected such that it never materializes as a standard (n,e,d,p,q)
  tuple in RAM. Memory extraction from the current Google Windows CDM is INFEASIBLE with this approach.

### Per-session-regeneration hypothesis (user) — assessment
* Research says real device identities are PROVISIONED + persistent (not per-session), stored
  encrypted. BUT in our bare-metal/test context "common" storage reads empty and the CDM makes zero
  persisting writes, and proxy.widevine.com is a TEST endpoint (provider=widevine_test) that may
  accept ephemeral/self-generated identities. So an ephemeral identity is plausible HERE specifically,
  though not confirmed (client_id is privacy-encrypted in the challenge, so not directly observable).

### Viable path forward: Android L3 extraction (KeyDive) — the established method
* KeyDive (stabbedbybrick/KeyDive, pypi keydive) extracts Widevine L3 device keys from ANDROID via
  Frida hooking of OEMCrypto/libwvctl on rooted devices, exporting pywidevine .wvd. This is how .wvd
  files are actually obtained in practice; there is no equivalent established tool for Windows Chrome.
* Requires: rooted Android device with Widevine L3 + frida-server (SDK>=33) or Ghidra pre-extracted funcs.
* The forged CDM (x1xwvforge) already works for proxy.widevine.com test content (field-10=5, decrypts),
  but real services need a properly provisioned identity + VMP signature (KeyDive issue #69).
