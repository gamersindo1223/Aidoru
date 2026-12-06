#!/usr/bin/env python3
"""build_bundle_index.py -- name -> on-disk path for every CGSS asset bundle.

    python -I tools/build_bundle_index.py

The cache is content-addressed (`cache/<hash[0:2]>/<hash>`), so a bundle cannot
be found from its name alone. The device's `manifest.db` supplies the mapping;
this joins it against what is actually on disk and writes

    <root>/viewer/Data/bundles.json

for the Unity project to load. Bundles the manifest knows about but that were
never downloaded are kept, marked `present: false`, so the viewer can say
"missing" instead of throwing a file-not-found at the user.
"""
import json
import os
import sqlite3
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
PROJ = os.path.dirname(HERE)
MANIFEST = os.path.join(PROJ, "work", "device", "cache", "manifest.db")

# The workspace moved to G:, and viewer-root.txt is the single place the viewer
# reads its root from; follow it here too so the two can never disagree.
if PROJ not in sys.path:
    sys.path.insert(0, PROJ)
from tools.re.config import load_game_config  # noqa: E402

def _root():
    override = os.path.join(PROJ, "viewer", "CGSSViewer", "viewer-root.txt")
    if os.path.exists(override):
        text = open(override, encoding="utf-8").read().strip()
        if text:
            return text.replace("\\", "/").rstrip("/")
    return str(load_game_config("cgss").root_dir).replace("\\", "/").rstrip("/")


ROOT = _root()
CACHE = os.path.join(ROOT, "cache")
OUT = os.path.join(ROOT, "viewer", "Data", "bundles.json")
OUT_BIN = os.path.join(ROOT, "viewer", "Data", "bundles.bin")

# Binary index layout, little-endian:
#   char[4] "CGBI", u16 version=1, u32 count,
#   count * ( u16 nameLen, name utf8, u16 hashLen, hash ascii, u64 size, u8 present )
# The viewer reads this instead of the 23 MB JSON: JsonUtility cannot express a
# dictionary, and a hand-rolled JSON scan over 220k names is slow and fragile.
BIN_MAGIC = b"CGBI"
BIN_VERSION = 1


def write_binary(payload, path):
    import struct
    bundles = payload["bundles"]
    tmp = path + ".tmp"
    with open(tmp, "wb") as fh:
        fh.write(BIN_MAGIC)
        fh.write(struct.pack("<HI", BIN_VERSION, len(bundles)))
        for name, v in bundles.items():
            nb = name.encode("utf-8")
            hb = (v["hash"] or "").encode("ascii", "replace")
            fh.write(struct.pack("<H", len(nb)))
            fh.write(nb)
            fh.write(struct.pack("<H", len(hb)))
            fh.write(hb)
            fh.write(struct.pack("<QB", int(v["size"] or 0), 1 if v["present"] else 0))
    os.replace(tmp, path)
    return os.path.getsize(path)


def main():
    if not os.path.exists(MANIFEST):
        sys.exit(f"no manifest: {MANIFEST}")
    con = sqlite3.connect(f"file:{MANIFEST}?mode=ro", uri=True)
    rows = con.execute("select name, hash, size from manifests").fetchall()

    bundles = {}
    present = 0
    bytes_present = 0
    for name, h, size in rows:
        if not h or len(h) < 3:
            continue
        path = os.path.join(CACHE, h[:2], h)
        ok = os.path.exists(path)
        if ok:
            present += 1
            bytes_present += os.path.getsize(path)
        bundles[name] = {"hash": h, "size": size or 0, "present": ok}

    payload = {"root": CACHE.replace("\\", "/"),
               "count": len(bundles), "present": present,
               "bytes_present": bytes_present,
               "bundles": bundles}
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    tmp = OUT + ".tmp"
    with open(tmp, "w", encoding="utf-8") as fh:
        json.dump(payload, fh, separators=(",", ":"))
    os.replace(tmp, OUT)

    comics = sum(1 for n in bundles if n.startswith("comic_"))
    live = sum(1 for n in bundles if n.startswith("live_"))
    print(f"{len(bundles):,} bundles in the manifest, {present:,} on disk "
          f"({bytes_present / 1e9:.2f} GB)")
    print(f"  comic_* {comics:,}   live_* {live:,}")
    print("wrote", OUT, f"({os.path.getsize(OUT) / 1e6:.1f} MB)")
    print("wrote", OUT_BIN, f"({write_binary(payload, OUT_BIN) / 1e6:.1f} MB)")


if __name__ == "__main__":
    main()
