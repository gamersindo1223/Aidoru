"""Shared helpers for the CGSS decode toolkit.

Cache layout: CDN files are stored as {md5[:2]}/{md5} (md5 = manifests.hash =
md5 of file content). resolve() maps a manifest asset name to its cache file.
"""
import os, sqlite3, struct

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MANIFEST = os.path.join(ROOT, "work", "device", "cache", "manifest.db")
CACHES = [r"E:/IdolMaster/cache", r"F:/IdolMaster_cache"]
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "out")

_con = sqlite3.connect(f"file:{MANIFEST}?mode=ro", uri=True)


def resolve(name):
    """manifest asset name -> local cache file path (or None)."""
    row = _con.execute("select hash,size from manifests where name=?", (name,)).fetchone()
    if not row:
        return None
    h, size = row
    for base in CACHES:
        p = os.path.join(base, h[:2], h)
        if os.path.exists(p) and (size == 0 or os.path.getsize(p) == size):
            return p
    return None


CDN = "https://asset-starlight-stage.akamaized.net/dl/resources/{cls}/{h2}/{h}"
PATHS = {"unity3d": "AssetBundles", "acb": "Sound", "awb": "Sound", "bytes": "Sound",
         "usm": "Movie"}
HEADERS = {"User-Agent": "Dalvik/2.1.0", "X-Unity-Version": "2020.3.8f1"}


def fetch(name, quiet=False):
    """resolve or download the asset (CDN + X-Unity-Version header); returns path."""
    p = resolve(name)
    if p:
        return p
    row = _con.execute("select hash,size from manifests where name=?", (name,)).fetchone()
    if not row:
        raise FileNotFoundError(name)
    h, size = row
    import urllib.request, hashlib
    ext = name.rsplit(".", 1)[1] if "." in name else "unity3d"
    cls = PATHS.get(ext, "AssetBundles")
    url = CDN.format(cls=cls, h2=h[:2], h=h)
    req = urllib.request.Request(url, headers=HEADERS)
    with urllib.request.urlopen(req, timeout=120) as r:
        data = r.read()
    if hashlib.md5(data).hexdigest() != h:
        raise ValueError(f"md5 mismatch for {name}")
    dst = os.path.join(CACHES[0], h[:2], h)
    os.makedirs(os.path.dirname(dst), exist_ok=True)
    with open(dst, "wb") as f:
        f.write(data)
    if not quiet:
        print(f"  fetched {name} ({len(data):,} B)")
    return dst


def find_names(pattern, limit=20):
    """glob-ish search over manifest names (SQL LIKE)."""
    pat = pattern.replace("*", "%")
    return [r[0] for r in _con.execute(
        "select name from manifests where name like ? limit ?", (pat, limit))]


def open_bundle(source):
    """source: asset name, cache path, or unpacked .unity3d file -> UnityPy env.
    Asset names are auto-fetched from the CDN when missing from cache."""
    import UnityPy
    if os.path.exists(source):
        path = source
    else:
        path = resolve(source)
        if not path:
            path = fetch(source, quiet=True)
    raw = open(path, "rb").read()
    if len(raw) > 16 and struct.unpack_from("<I", raw, 0)[0] == 100:
        # device/CDN container: u32 100 | u32 raw_size | u32 comp_size | u32 method + raw LZ4 block
        raw_size, _, method = struct.unpack_from("<III", raw, 4)
        if method == 1:
            import lz4.block
            raw = lz4.block.decompress(raw[16:], uncompressed_size=raw_size)
    return UnityPy.load(raw)


def text_asset_bytes(obj):
    sc = obj.m_Script
    if isinstance(sc, str):
        return sc.encode("utf-8", "surrogateescape")
    return bytes(sc)


def ensure_out(sub=""):
    d = os.path.join(OUT, sub) if sub else OUT
    os.makedirs(d, exist_ok=True)
    return d
