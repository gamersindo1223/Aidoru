"""Shared helpers for the CGSS decode toolkit.

Cache layout: CDN files are stored as {md5[:2]}/{md5} (md5 = manifests.hash =
md5 of file content). resolve() maps a manifest asset name to its cache file.
"""
import os, sqlite3, struct, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if ROOT not in sys.path:
    sys.path.insert(0, ROOT)

from generated.cgss_generated import (  # noqa: E402
    CDN_ASSET_CLASSES,
    CDN_DEFAULT_ASSET_CLASS,
    CDN_HEADERS,
    CDN_URL_TEMPLATE,
    FORMATS,
)
from tools.re.config import load_game_config  # noqa: E402

_CFG = load_game_config("cgss")
MANIFEST = str(_CFG.manifest_db_path)
CACHES = [str(p) for p in _CFG.cache_dirs]
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "out")

_con = None


def _db():
    global _con
    if _con is None:
        _con = sqlite3.connect(f"file:{MANIFEST}?mode=ro", uri=True)
    return _con


def resolve(name):
    """manifest asset name -> local cache file path (or None)."""
    row = _db().execute("select hash,size from manifests where name=?", (name,)).fetchone()
    if not row:
        return None
    h, size = row
    for base in CACHES:
        p = os.path.join(base, h[:2], h)
        if os.path.exists(p) and (size == 0 or os.path.getsize(p) == size):
            return p
    return None


def fetch(name, quiet=False):
    """resolve or download the asset (CDN + config headers); returns path."""
    p = resolve(name)
    if p:
        return p
    row = _db().execute("select hash,size from manifests where name=?", (name,)).fetchone()
    if not row:
        raise FileNotFoundError(name)
    h, _size = row
    import urllib.request, hashlib
    ext = name.rsplit(".", 1)[1] if "." in name else "unity3d"
    cls = CDN_ASSET_CLASSES.get(ext, CDN_DEFAULT_ASSET_CLASS)
    url = CDN_URL_TEMPLATE.format(asset_class=cls, hash_prefix=h[:2], hash=h)
    req = urllib.request.Request(url, headers=CDN_HEADERS)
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
    return [r[0] for r in _db().execute(
        "select name from manifests where name like ? limit ?", (pat, limit))]


def open_bundle(source):
    """source: asset name, cache path, or unpacked .unity3d file -> UnityPy env."""
    import UnityPy
    if os.path.exists(source):
        path = source
    else:
        path = resolve(source)
        if not path:
            path = fetch(source, quiet=True)
    raw = open(path, "rb").read()
    lz4_cfg = FORMATS["lz4_container"]
    hdr_size = int(lz4_cfg["header_size"])
    if len(raw) > hdr_size and struct.unpack_from("<I", raw, 0)[0] == int(lz4_cfg["magic_u32_le"]):
        raw_size, comp_size, method = struct.unpack_from("<III", raw, 4)
        if method == int(lz4_cfg["method_lz4_raw"]):
            import lz4.block
            raw = lz4.block.decompress(raw[hdr_size:hdr_size + comp_size], uncompressed_size=raw_size)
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
