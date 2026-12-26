#!/usr/bin/env python3
"""Dump Chrome CdmStorage.db schema and rows."""
import sqlite3, os

path = os.path.join(os.environ.get('TEMP', '.'), 'CdmStorage_copy.db')
con = sqlite3.connect(f'file:{path}?mode=ro', uri=True)
cur = con.cursor()
print("Tables:")
for row in cur.execute("SELECT name, sql FROM sqlite_master WHERE type='table'"):
    print(f"  {row[0]}: {row[1]}")
for (name,) in cur.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall():
    print(f"\n== {name} ==")
    cols = [c[1] for c in cur.execute(f"PRAGMA table_info({name})")]
    print(f"  columns: {cols}")
    rows = cur.execute(f"SELECT * FROM {name}").fetchall()
    print(f"  rows: {len(rows)}")
    for r in rows:
        out = []
        for v in r:
            if isinstance(v, bytes):
                out.append(f"<{len(v)} bytes head={v[:16].hex()}>")
            else:
                out.append(repr(v))
        print("   ", " | ".join(out))
con.close()
