#!/usr/bin/env python3
"""Unpack MiriShita asset cache (16-byte header + raw LZ4 block) and rename via manifest md5.

Usage: python tools/unpack_cache.py <cache_dir> <out_dir> [--manifest path/to/manifest.db]
Files that are not the 100-header/LZ4 container are copied as-is (e.g. CRI ACB audio).
"""
import argparse, hashlib, json, os, sqlite3, struct, sys
from concurrent.futures import ThreadPoolExecutor

try:
    import lz4.block as lz4block
except ImportError:
    sys.exit("pip install lz4")

HDR = struct.Struct("<IIII")  # magic=100, raw_size, comp_size, method=1


def load_manifest(db):
    """md5(cached file) -> (name, category, size)"""
    if not db or not os.path.exists(db):
        return {}
    con = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
    return {h: (n, c, s) for n, h, c, s in
            con.execute("select name, hash, category, size from manifests")}


def unpack(data):
    magic, raw, comp, method = HDR.unpack_from(data)
    if magic != 100 or method != 1 or comp + 16 > len(data):
        return None
    out = lz4block.decompress(data[16:16 + comp], uncompressed_size=raw)
    return out if len(out) == raw else None


def one(args):
    src, root, out_root, manifest = args
    rel = os.path.relpath(src, root)
    data = open(src, "rb").read()
    md5 = hashlib.md5(data).hexdigest()
    name, cat, _size = manifest.get(md5, (None, "", 0))
    body = unpack(data)
    is_lz4 = body is not None
    ext = os.path.splitext(name)[1].lower() if name else ""
    if is_lz4 and name:
        rel_out = os.path.join(cat or "common", name)
    else:
        rel_out = os.path.join("_raw" if body is None else (cat or "common"),
                               name or (md5 + (ext or ".bin")))
    if body is None:
        body = data
    dst = os.path.join(out_root, rel_out)
    if not os.path.exists(dst):
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        with open(dst, "wb") as fh:
            fh.write(body)
    return rel, rel_out, len(body), is_lz4, name is not None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src")
    ap.add_argument("out")
    ap.add_argument("--manifest", default=os.path.join(
        os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
        "work", "device", "cache", "manifest.db"))
    ap.add_argument("--jobs", type=int, default=8)
    a = ap.parse_args()

    manifest = load_manifest(a.manifest)
    files = [os.path.join(dp, f) for dp, _d, fs in os.walk(a.src) for f in fs]
    print(f"{len(files)} files, manifest {len(manifest)} entries -> {a.out}")
    stats = {"lz4": 0, "raw": 0, "named": 0, "bytes": 0}
    with ThreadPoolExecutor(a.jobs) as ex:
        for i, (rel, rel_out, n, is_lz4, named) in enumerate(
                ex.map(one, [(f, a.src, a.out, manifest) for f in files]), 1):
            stats["lz4" if is_lz4 else "raw"] += 1
            stats["named" if named else "unnamed"] = stats.get("named" if named else "unnamed", 0) + 1
            stats["bytes"] += n
            if i % 500 == 0:
                print(i, stats, flush=True)
    print("done", json.dumps(stats))


if __name__ == "__main__":
    main()
