"""Write the list of manifest bundles that are not on disk yet.

Reads the device manifest (name, hash, size) and stats each hash under the
cache root. The result is the ``--list`` input for cdn_pull.py:

    python -I tools/missing_bundles.py --cache G:/R/Aidoru/cache \\
        --out work/missing_now.json

Master-data files (.bdb/.mdb) and movies (.usm) are never on the bundle CDN, so
they are counted separately and left out of the fetch list.
"""
import argparse
import json
import os
import sqlite3
import sys

DEFAULT_DB = os.path.join("work", "device", "cache", "manifest.db")
NOT_ON_CDN = (".bdb", ".mdb", ".usm")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", default=DEFAULT_DB)
    ap.add_argument("--cache", required=True)
    ap.add_argument("--out", required=True)
    args = ap.parse_args()

    db = sqlite3.connect(args.db)
    rows = db.execute("select name, hash, size from manifests").fetchall()

    missing, skipped = [], []
    for name, digest, size in rows:
        path = os.path.join(args.cache, digest[:2], digest)
        if os.path.exists(path):
            continue
        if name.lower().endswith(NOT_ON_CDN):
            skipped.append((name, digest, size))
        else:
            missing.append((name, digest, size))

    missing.sort(key=lambda r: r[2])
    with open(args.out, "w", encoding="utf-8") as fh:
        json.dump(missing, fh)

    print(f"{len(rows):,} manifest entries")
    print(f"{len(missing):,} missing and fetchable, {sum(r[2] for r in missing)/1e9:.2f} GB")
    print(f"{len(skipped):,} missing but never on the CDN, {sum(r[2] for r in skipped)/1e9:.2f} GB")
    for name, _, _ in skipped[:5]:
        print(f"   {name}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
