#!/usr/bin/env python3
"""Parallel CDN downloader for CGSS asset bundles.

URL scheme (configured in games/cgss.yaml, requires X-Unity-Version header):
    <cdn_url_template> -> {asset_class}/{hash_prefix}/{hash}
where md5 = manifests.hash = md5 of the downloaded file content.

Files land in <out>/{h2}/{h}. md5 verified against manifest; resumable via state file.

Usage:
  python tools/cdn_pull.py --out <cache_dir> [--workers 48] [--limit N]
      [--min-free-gb 12] [--priority 3d,spine,live,song,bgm,chara] [--only-prefix x[,y]]
"""
import argparse, hashlib, json, os, shutil, sqlite3, sys, threading, time, urllib.request, urllib.error
from concurrent.futures import ThreadPoolExecutor

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if REPO_ROOT not in sys.path:
    sys.path.insert(0, REPO_ROOT)
from generated.cgss_generated import (  # noqa: E402
    CDN_ASSET_CLASSES as PATHS,
    CDN_DEFAULT_ASSET_CLASS,
    CDN_HEADERS as _BASE_HEADERS,
    CDN_URL_TEMPLATE,
)

HEADERS = dict(_BASE_HEADERS, **{"Accept-Encoding": "identity"})


def load_names(manifest_path):
    con = sqlite3.connect(f"file:{manifest_path}?mode=ro", uri=True)
    rows = con.execute("select name,hash,size from manifests").fetchall()
    return rows


def prio_key(name, order):
    n = name.replace("/", "_")
    for i, p in enumerate(order):
        if n.startswith(p):
            return i
    return len(order)


def fetch(h, dst, ext="unity3d", retries=3):
    url = CDN_URL_TEMPLATE.format(
        asset_class=PATHS.get(ext, CDN_DEFAULT_ASSET_CLASS),
        hash_prefix=h[:2],
        hash=h,
    )
    last = None
    for _ in range(retries):
        try:
            req = urllib.request.Request(url, headers=HEADERS)
            with urllib.request.urlopen(req, timeout=60) as r:
                data = r.read()
            if hashlib.md5(data).hexdigest() != h:
                return "md5-mismatch", len(data)
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            with open(dst, "wb") as f:
                f.write(data)
            return "ok", len(data)
        except Exception as e:
            last = f"{type(e).__name__}"
            time.sleep(0.5)
    return last or "error", 0


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--manifest", default="work/device/cache/manifest.db")
    ap.add_argument("--out", required=True)
    ap.add_argument("--workers", type=int, default=48)
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--min-free-gb", type=float, default=12)
    ap.add_argument("--priority", default="3d,spine,room_spine,live,song,bgm,chara,bg,story")
    ap.add_argument("--only-prefix", default="")
    ap.add_argument("--list", default="", help="json file of [(name,hash,size)] to fetch")
    ap.add_argument("--state", default=None)
    a = ap.parse_args()
    state_path = a.state or os.path.join(a.out, "_state.json")
    os.makedirs(a.out, exist_ok=True)
    done = set()
    if os.path.exists(state_path):
        done = {tuple(x) for x in json.load(open(state_path))["done"]}
        print(f"resume: {len(done)} already done")
    order = [p.strip() for p in a.priority.split(",") if p.strip()]
    only = [p.strip() for p in a.only_prefix.replace("/", "_").split(",") if p.strip()]
    if a.list:
        import json as _json
        rows = [tuple(x) for x in _json.load(open(a.list))]
    else:
        rows = load_names(a.manifest)
    queue = []
    for name, h, size in rows:
        n = name.replace("/", "_")
        if only and not n.startswith(tuple(only)):
            continue
        if (h, size) in done:
            continue
        dst = os.path.join(a.out, h[:2], h)
        if os.path.exists(dst) and os.path.getsize(dst) == size:
            continue
        queue.append((prio_key(name, order), name, h, size))
    queue.sort(key=lambda x: x[0])
    if a.limit:
        queue = queue[:a.limit]
    print(f"queue: {len(queue)} files ({sum(q[3] for q in queue)/1e9:.1f} GB), workers={a.workers}")
    lock = threading.Lock()
    stats = {"ok": 0, "fail": 0, "mb": 0.0, "skipdisk": 0, "t0": time.time(), "failures": []}

    def work(item):
        _, name, h, size = item
        with lock:
            free = shutil.disk_usage(a.out).free
            if free < a.min_free_gb * 1e9:
                stats["skipdisk"] += 1
                return
        ext = name.rsplit(".", 1)[1] if "." in name else "unity3d"
        st, nbytes = fetch(h, os.path.join(a.out, h[:2], h), ext)
        with lock:
            if st == "ok":
                stats["ok"] += 1
                stats["mb"] += nbytes / 1e6
            else:
                stats["fail"] += 1
                stats["failures"].append(f"{h} {st} {name}")

    def report():
        el = time.time() - stats["t0"]
        rate = stats["mb"] / el if el > 0 else 0
        print(f"[{time.strftime('%H:%M:%S')}] ok={stats['ok']} fail={stats['fail']} "
              f"{stats['mb']/1000:.2f} GB, {rate:.1f} MB/s, el={el/60:.1f}min", flush=True)

    t = 0
    with ThreadPoolExecutor(a.workers) as ex:
        for _ in ex.map(work, queue):
            t += 1
            if t % 500 == 0:
                report()
            if stats["skipdisk"] > 200:
                print("disk too low, stopping", flush=True)
                break
    report()
    json.dump({"done": [[h, s] for _, _n, h, s in queue], "failures": stats["failures"]},
              open(state_path, "w"))
    if stats["failures"]:
        print("failures (first 20):")
        for f in stats["failures"][:20]:
            print(" ", f)


if __name__ == "__main__":
    main()
