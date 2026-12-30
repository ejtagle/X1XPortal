#!/usr/bin/env python3
# flow_check.py — verify the bare-metal license flow completed (so a negative key
# scan is trustworthy, not a timing artifact).
import re, sys
fn = sys.argv[1] if len(sys.argv) > 1 else 'e9_qemu.bin'
o = open(fn, 'rb').read()
print('e9 len', len(o))
print('=== CHALLENGE_HEX sizes ===')
for m in re.finditer(rb'CHALLENGE_HEX:([0-9a-fA-F]+)', o):
    print('  ', len(m.group(1))//2, 'B  head', m.group(1)[:16].decode())
print('=== mailbox license lens ===')
for m in re.finditer(rb'mailbox license len=([0-9a-f]+)', o):
    print('  ', int(m.group(1), 16))
print('=== UpdateSession returned count ===', o.count(b'UpdateSession returned'))
print('=== OnSessionMessage (host) ===')
for m in re.finditer(rb'OnSessionMessage type=(\S+) len=(\S+)', o):
    print('  type', m.group(1).decode(), 'len', m.group(2).decode())
print('=== OnRejectPromise ===')
for m in re.finditer(rb'OnRejectPromise promise=(\S+) exc=(\S+) sys=(\S+)', o):
    print('  ', m.group(0).decode()[:70])
print('=== fio Open/Write names ===')
for m in re.finditer(rb'\[fio\] (Open|Write) "([^"]*)"', o):
    print('  ', m.group(1).decode(), m.group(2).decode())
print('=== markers ===', 'KDONE' if b'KDONE' in o else '-',
      'PRIVACY' if b'PRIVACY' in o else '-',
      'OnSessionKeysChange' if b'KeysChange' in o else '-')
