

### WVD-EXTRACTION Round 3 — older CDM 4.10.2557.0 ruled out (same hardening)

* File-level analysis of the older Firefox CDM 4.10.2557.0 (11.8 MB) vs current Chrome 159 /
  4.10.3112.0 (21.9 MB), via tools/WvdExtract/pe_analyze.py:
    - OLDER: .text H=6.803, .rdata H=7.901 (5.5MB encrypted at rest), one 52KB high-entropy blob
      @file_off 0x68d000, 0 embedded plaintext RSA keys.
    - CURRENT: .text H=6.794, .rdata H=7.975 (14.9MB), one 60KB blob @0x7c1000, 0 embedded keys.
* Same protection model (obfuscated .text + encrypted .rdata + a single ~52-60KB high-entropy blob).
  The older CDM is NOT a weaker target => option "try older Firefox CDM" ruled out.
* Remaining Windows-CDM avenues (all low-probability given white-box evidence): capture DURING modexp
  via QEMU watchpoints/tracing; static RE of the .rdata decryption scheme. Viable path remains
  Android L3 extraction via KeyDive (needs a rooted Android device).
