

### WVD-EXTRACTION Round 2 — TIMING CORRECTION: round-1 negative result was inconclusive

* Root cause found: the round-1 memdump was captured at the FIRST mailbox-wait, which occurs after
  only the 2-byte 0804 service-cert request. The device key actually signs the 4268-byte PRIVACY
  challenge (SignedMessage type=1, 128-byte RSA-1024 signature), generated later during
  UpdateSession(service-cert). mailbox.py was NOT running for that capture, so the guest read a
  stale/empty mailbox (license len=0), UpdateSession made no progress (msg count stayed 0), and the
  privacy challenge was NEVER generated => the device key was never used for signing at dump time.
  Therefore round-1 "no plaintext key" is INCONCLUSIVE, not evidence of protection.
* Host model confirmed (wvhost.c): CDM opens its key-storage row "common" via FileIO (Read -> 0 bytes,
  empty in bare-metal), RequestStorageId/SetStorageId (id "x1xwv-storage-1!"), and made ZERO fio
  Writes (it does not persist a key here). Timers/challenge flow run through host_pump -> TimerExpired.
* Correction applied: capture_key.py now triggers on the LARGE (>=2000 B) CHALLENGE_HEX (the privacy
  challenge), and the full flow is driven by mailbox.py (POSTs each challenge to proxy.widevine.com,
  writes responses to hd.img LBA 50000). Experiment running: QEMU + mailbox.py + capture_key.py ->
  memdump_priv.bin at the privacy-challenge point (immediately after device-key signing).
