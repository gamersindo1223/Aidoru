#!/usr/bin/env python3
"""CGSS IL2CPP MCP - offline IL2CPP dump + adb extraction.

Sources:
* APK / libil2cpp.so / global-metadata.dat pulled from the MuMu device into work/
* Il2CppDumper output: work/dump/dump.cs (Unity 2022.3.62f2, metadata v31, arm64)

Register as an MCP stdio server (see README.md).
"""
from __future__ import annotations

import itertools
import json
import os
import re
import shutil
import subprocess
import sys
import time
from functools import lru_cache

from mcp.server.fastmcp import FastMCP

# ------------------------------------------------------------------ config
ROOT = os.environ.get("IDOL_ROOT") or os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if ROOT not in sys.path:
    sys.path.insert(0, ROOT)
from generated.cgss_generated import PACKAGE_ID as _DEFAULT_PACKAGE_ID  # noqa: E402
PACKAGE = os.environ.get("IDOL_PACKAGE", _DEFAULT_PACKAGE_ID)
SERIAL = os.environ.get("IDOL_SERIAL", "")
MUMU_PORTS = os.environ.get("IDOL_ADB_PORTS", "16384,7555,5555").split(",")

TOOLS_DIR = os.path.join(ROOT, "tools", "Il2CppDumper")
DUMPER = os.path.join(TOOLS_DIR, "Il2CppDumper.exe")
DUMP_CS = os.path.join(ROOT, "work", "dump", "dump.cs")
INDEX_PATH = os.path.join(ROOT, "work", "dump", "index.json")
APK_DIR = os.path.join(ROOT, "work", "apk")
LIB_DIR = os.path.join(ROOT, "work", "lib")
META_DIR = os.path.join(ROOT, "work", "metadata")
OUT_DIR = os.path.join(ROOT, "work", "device")

mcp = FastMCP("idolmaster")


# ------------------------------------------------------------------ adb
def _run(cmd: list[str], timeout: int = 300) -> dict:
    try:
        p = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout,
                           errors="replace", stdin=subprocess.DEVNULL)
        return {"ok": p.returncode == 0, "out": p.stdout.strip(), "err": p.stderr.strip()}
    except subprocess.TimeoutExpired:
        return {"ok": False, "out": "", "err": f"timeout after {timeout}s"}
    except OSError as e:
        return {"ok": False, "out": "", "err": str(e)}


def _serial() -> str:
    global SERIAL
    if SERIAL:
        return SERIAL
    out = _run(["adb", "devices"], 15)["out"]
    lines = [l.split()[0] for l in out.splitlines()[1:] if "	device" in l]
    if not lines:
        for port in MUMU_PORTS:
            _run(["adb", "connect", f"127.0.0.1:{port.strip()}"], 15)
        out = _run(["adb", "devices"], 15)["out"]
        lines = [l.split()[0] for l in out.splitlines()[1:] if "	device" in l]
    SERIAL = lines[0] if lines else ""
    return SERIAL


def _adb(*args: str, timeout: int = 300) -> dict:
    s = _serial()
    if not s:
        return {"ok": False, "err": "no adb device (start the emulator or set IDOL_SERIAL)"}
    return _run(["adb", "-s", s, *args], timeout)


def _find_binary(name: str, root: str) -> str:
    for dirpath, _dirs, files in os.walk(root):
        if name in files:
            return os.path.join(dirpath, name)
    return ""


# ------------------------------------------------------------------ dump.cs index
_RE_DECL = re.compile(
    r"^\s*(?:\[[^\]]*\]\s*)*"
    r"(?:(?:public|internal|private|protected|sealed|abstract|static|readonly|partial)\s+)*"
    r"(class|struct|interface|enum)\s+"
    r"([A-Za-z_<>.`0-9]+)"
    r"(?:\s*:\s*([^{]*?))?"
    r"\s*(?:\{)?\s*//\s*TypeDefIndex:\s*(\d+)"
)
_RE_FIELD = re.compile(r"^\s*(.*?)\s+([A-Za-z_<>0-9\[\].,`]+)\s*;\s*//\s*(0x[0-9A-Fa-f]+)\s*$")
_RE_RVA = re.compile(r"//\s*RVA:\s*(0x[0-9A-Fa-f]+)")

_index: dict | None = None


def _build_index() -> dict:
    types: dict[str, dict] = {}
    ns = ""
    with open(DUMP_CS, "r", encoding="utf-8", errors="replace") as fh:
        for lineno, raw in enumerate(fh, 1):
            if raw.startswith("// Namespace:"):
                ns = raw[len("// Namespace:"):].strip()
                continue
            if "TypeDefIndex:" not in raw:
                continue
            m = _RE_DECL.match(raw)
            if not m:
                continue
            kind, name, parent, tdi = m.group(1), m.group(2), (m.group(3) or "").strip(), int(m.group(4))
            rec = {"ns": ns, "kind": kind, "parent": parent, "tdi": tdi, "line": lineno, "full": name}
            types.setdefault(name, rec)
            types.setdefault(name.rsplit(".", 1)[-1], rec)
    return {"dump": DUMP_CS, "built": time.time(), "count": len(types), "types": types}


def index() -> dict:
    global _index
    if _index is not None:
        return _index
    if os.path.exists(INDEX_PATH):
        try:
            with open(INDEX_PATH, "r", encoding="utf-8") as fh:
                data = json.load(fh)
            if data.get("dump") == DUMP_CS and os.path.getmtime(DUMP_CS) <= data.get("built", 0):
                _index = data
                return _index
        except Exception:
            pass
    if not os.path.exists(DUMP_CS):
        return {"count": 0, "types": {}}
    _index = _build_index()
    try:
        os.makedirs(os.path.dirname(INDEX_PATH), exist_ok=True)
        with open(INDEX_PATH, "w", encoding="utf-8") as fh:
            json.dump(_index, fh)
    except Exception:
        pass
    return _index


@lru_cache(maxsize=128)
def _read_body(start_line: int, max_lines: int = 4000) -> tuple[str, ...]:
    out: list[str] = []
    with open(DUMP_CS, "r", encoding="utf-8", errors="replace") as fh:
        for i, raw in enumerate(itertools.islice(fh, start_line - 1, None), start_line):
            out.append(raw.rstrip("\n"))
            if i > start_line and raw.startswith("}"):
                break
            if len(out) >= max_lines:
                out.append("// ... (truncated)")
                break
    return tuple(out)


def _parse_members(body: tuple[str, ...]) -> dict:
    fields, methods = [], []
    pending_rva = None
    for line in body:
        rm = _RE_RVA.search(line)
        if rm and line.lstrip().startswith("//"):
            pending_rva = rm.group(1)
            continue
        fm = _RE_FIELD.match(line)
        if fm:
            decl = fm.group(1).strip()
            fields.append({"name": fm.group(2), "decl": decl,
                           "offset": fm.group(3), "static": "static" in decl})
            continue
        if pending_rva and "(" in line and line.rstrip().endswith("}"):
            sig = line.strip()
            if not sig.startswith("//"):
                methods.append({"rva": pending_rva, "sig": sig.rstrip("{ ").strip()})
            pending_rva = None
    return {"fields": fields, "methods": methods}


def _lookup(name: str):
    types = index()["types"]
    if name in types:
        return name, types[name]
    low = name.lower()
    for k, v in types.items():
        if k.lower() == low:
            return k, v
    return None, None


# ------------------------------------------------------------------ tools: status / device
@mcp.tool()
def status() -> dict:
    """Health check: device, APK/lib/metadata artifacts, dump size, indexed types."""
    s = _serial()
    dev = _adb("shell", "getprop ro.product.cpu.abi", timeout=20) if s else {"out": ""}
    idx = index()
    return {
        "root": ROOT,
        "serial": s,
        "device_abi": dev.get("out", ""),
        "package": PACKAGE,
        "apk_files": sorted(os.listdir(APK_DIR)) if os.path.isdir(APK_DIR) else [],
        "dump_cs": DUMP_CS,
        "dump_cs_bytes": os.path.getsize(DUMP_CS) if os.path.exists(DUMP_CS) else 0,
        "types_indexed": idx.get("count", 0),
        "dumper": DUMPER,
        "dumper_present": os.path.exists(DUMPER),
    }


@mcp.tool()
def adb_devices() -> dict:
    """List adb devices; auto-connects MuMu ports (16384, 7555, 5555) when empty."""
    before = _run(["adb", "devices", "-l"], 15)
    s = _serial()
    return {"devices": _run(["adb", "devices", "-l"], 15)["out"], "selected": s,
            "before": before["out"]}


@mcp.tool()
def device_ls(path: str) -> str:
    """List a device path (e.g. /sdcard/Android/data/<pkg>/files)."""
    r = _adb("shell", f"ls -la '{path}'", timeout=60)
    return (r["out"] + ("\n" + r["err"] if r["err"] else "")).strip()


@mcp.tool()
def device_pull(path: str, name: str = "") -> dict:
    """Pull a file or directory from the device into work/device/<name>."""
    if not path:
        return {"error": "path required"}
    os.makedirs(OUT_DIR, exist_ok=True)
    dest = os.path.join(OUT_DIR, name or os.path.basename(path.rstrip("/")) or "pull")
    r = _adb("pull", path, dest, timeout=1800)
    r["dest"] = dest
    if os.path.isdir(dest):
        r["files"] = sum(len(f) for _r, _d, f in os.walk(dest))
        r["bytes"] = sum(os.path.getsize(os.path.join(dp, f)) for dp, _d, fs in os.walk(dest) for f in fs)
    return r


@mcp.tool()
def adb_shell(command: str) -> str:
    """Run a shell command on the device via adb (e.g. 'pm path jp.co...', 'ls /sdcard')."""
    r = _adb("shell", command, timeout=120)
    return (r["out"] + ("\n" + r["err"] if r["err"] else "")).strip()


# ------------------------------------------------------------------ tools: APK
def _apk_path(apk: str) -> str:
    return apk if os.path.isabs(apk) else os.path.join(APK_DIR, apk)


@mcp.tool()
def pull_apk(package: str = PACKAGE) -> dict:
    """Resolve and pull every installed APK (base + splits) to work/apk."""
    r = _adb("shell", "pm", "path", package, timeout=60)
    paths = [l.strip()[len("package:"):] for l in r["out"].splitlines() if l.startswith("package:")]
    if not paths:
        return {"error": f"no APKs for {package}", "adb": r}
    os.makedirs(APK_DIR, exist_ok=True)
    pulled = []
    for p in paths:
        dest = os.path.join(APK_DIR, os.path.basename(p))
        pr = _adb("pull", p, dest, timeout=1800)
        pulled.append({"src": p, "dest": dest, "ok": pr["ok"],
                       "bytes": os.path.getsize(dest) if os.path.exists(dest) else 0})
    return {"package": package, "apks": pulled}


@mcp.tool()
def list_apk(apk: str = "", filter: str = "") -> dict:
    """List entries of an APK (work/apk/<name> or absolute). Filter is a substring."""
    import zipfile
    path = _apk_path(apk)
    if not apk or not os.path.exists(path):
        return {"error": f"apk not found: {path}",
                "available": sorted(os.listdir(APK_DIR)) if os.path.isdir(APK_DIR) else []}
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
    hits = [n for n in names if filter.lower() in n.lower()] if filter else names
    return {"apk": path, "entries": len(names), "matches": len(hits), "list": hits[:2000]}


@mcp.tool()
def extract_entry(apk: str, entry: str, out_name: str = "") -> dict:
    """Extract one APK entry into work/. il2cpp/metadata land in their dumper dirs,
    everything else in work/device/."""
    import zipfile
    path = _apk_path(apk)
    if not os.path.exists(path):
        return {"error": f"apk not found: {path}"}
    low = entry.lower()
    dest_dir = LIB_DIR if low.endswith("libil2cpp.so") else (
        META_DIR if low.endswith("global-metadata.dat") else OUT_DIR)
    os.makedirs(dest_dir, exist_ok=True)
    dest = os.path.join(dest_dir, out_name or os.path.basename(entry))
    try:
        with zipfile.ZipFile(path) as z, z.open(entry) as src, open(dest, "wb") as dst:
            shutil.copyfileobj(src, dst)
    except KeyError:
        return {"error": f"entry not in apk: {entry}", "hint": "use list_apk(filter=...)"}
    return {"dest": dest, "bytes": os.path.getsize(dest)}


@mcp.tool()
def fetch_game_binaries(package: str = PACKAGE) -> dict:
    """One shot: pull APKs, extract libil2cpp.so + global-metadata.dat for the dumper."""
    import zipfile
    pulled = pull_apk(package)
    if "error" in pulled:
        return pulled
    found = []
    for a in pulled["apks"]:
        if not a["ok"]:
            continue
        with zipfile.ZipFile(a["dest"]) as z:
            for n in z.namelist():
                if n.endswith("libil2cpp.so") or n.endswith("global-metadata.dat"):
                    found.append(extract_entry(a["dest"], n))
    return {"apks": pulled["apks"], "extracted": found}


# ------------------------------------------------------------------ tools: dumper
@mcp.tool()
def dump_il2cpp(force: bool = False) -> dict:
    """Run the bundled Il2CppDumper over work/lib + work/metadata, then move dump.cs to
    work/dump/dump.cs. Returns log tail and the new type count."""
    if os.path.exists(DUMP_CS) and not force:
        return {"skipped": True, "dump_cs": DUMP_CS, "bytes": os.path.getsize(DUMP_CS),
                "hint": "pass force=true to re-dump"}
    lib = _find_binary("libil2cpp.so", LIB_DIR)
    meta = _find_binary("global-metadata.dat", META_DIR)
    if not lib or not meta:
        return {"error": "missing binaries", "lib": lib, "metadata": meta,
                "hint": "call fetch_game_binaries() first"}
    env = dict(os.environ, DOTNET_ROLL_FORWARD="LatestMajor")
    p = subprocess.run([DUMPER, lib, meta], cwd=TOOLS_DIR, capture_output=True, text=True,
                       timeout=1800, errors="replace", stdin=subprocess.DEVNULL, env=env)
    log = ((p.stdout or "") + (p.stderr or "")).strip()
    produced = os.path.join(TOOLS_DIR, "dump.cs")
    if not os.path.exists(produced):
        return {"error": "dumper produced no dump.cs", "returncode": p.returncode,
                "log_tail": log[-1500:]}
    os.makedirs(os.path.dirname(DUMP_CS), exist_ok=True)
    if os.path.exists(DUMP_CS):
        shutil.copy2(DUMP_CS, DUMP_CS + ".prev")
    shutil.move(produced, DUMP_CS)
    global _index
    _index = None
    if os.path.exists(INDEX_PATH):
        os.remove(INDEX_PATH)
    idx = index()
    return {"dump_cs": DUMP_CS, "bytes": os.path.getsize(DUMP_CS),
            "types_indexed": idx["count"], "returncode": p.returncode, "log_tail": log[-800:]}


# ------------------------------------------------------------------ tools: queries
@mcp.tool()
def find_types(query: str, namespace: str = "", limit: int = 40) -> list[dict]:
    """Search type names (case-insensitive substring), optionally within a namespace."""
    types = index()["types"]
    q, nq = query.lower(), namespace.lower()
    hits, seen = [], set()
    for k, v in types.items():
        if v["tdi"] in seen or q not in k.lower() or (nq and nq not in v["ns"].lower()):
            continue
        seen.add(v["tdi"])
        hits.append({"name": v["full"], "namespace": v["ns"], "kind": v["kind"],
                     "parent": v["parent"], "typedef_index": v["tdi"], "dump_line": v["line"]})
        if len(hits) >= limit:
            break
    hits.sort(key=lambda h: (h["namespace"], h["name"]))
    return hits


@mcp.tool()
def get_type(name: str, max_methods: int = 300) -> dict:
    """Full type declaration: fields (offset, static) and methods (RVA).
    arm64: VA = module base + RVA."""
    key, rec = _lookup(name)
    if not rec:
        return {"error": f"type not found: {name}", "hint": "try find_types()"}
    members = _parse_members(_read_body(rec["line"]))
    return {"name": rec["full"], "namespace": rec["ns"], "kind": rec["kind"],
            "parent": rec["parent"], "typedef_index": rec["tdi"], "dump_line": rec["line"],
            "field_count": len(members["fields"]), "method_count": len(members["methods"]),
            "fields": members["fields"], "methods": members["methods"][:max_methods],
            "methods_truncated": len(members["methods"]) > max_methods,
            "note": "arm64: VA = module base + RVA"}


@mcp.tool()
def get_fields(name: str) -> dict:
    """Fields of a type: name, declared type, byte offset, static flag."""
    key, rec = _lookup(name)
    if not rec:
        return {"error": f"type not found: {name}"}
    return {"name": rec["full"], "namespace": rec["ns"],
            "fields": _parse_members(_read_body(rec["line"]))["fields"]}


@mcp.tool()
def get_methods(name: str, max_methods: int = 300) -> dict:
    """Methods of a type with RVA and signature."""
    key, rec = _lookup(name)
    if not rec:
        return {"error": f"type not found: {name}"}
    m = _parse_members(_read_body(rec["line"]))
    return {"name": rec["full"], "namespace": rec["ns"], "method_count": len(m["methods"]),
            "methods": m["methods"][:max_methods]}


@mcp.tool()
def find_members(query: str, limit: int = 60, kinds: str = "field,method") -> list[dict]:
    """Search field/method names across every type in one pass. Example: 'Live', 'Music'."""
    want_f, want_m = "field" in kinds, "method" in kinds
    q = query.lower()
    hits: list[dict] = []
    cur = ""
    with open(DUMP_CS, "r", encoding="utf-8", errors="replace") as fh:
        for raw in fh:
            if "TypeDefIndex:" in raw:
                m = _RE_DECL.match(raw)
                if m:
                    cur = m.group(2)
                continue
            if q not in raw.lower():
                continue
            line = raw.rstrip()
            fm = _RE_FIELD.match(line)
            if want_f and fm:
                hits.append({"type": cur, "kind": "field", "name": fm.group(2),
                             "decl": fm.group(1).strip(), "offset": fm.group(3)})
            elif want_m and "(" in line and line.endswith("}"):
                mm = re.search(r"([A-Za-z_]\w*)\s*\(", line)
                if mm:
                    hits.append({"type": cur, "kind": "method", "name": mm.group(1),
                                 "sig": line.strip()})
            if len(hits) >= limit:
                break
    return hits



# ------------------------------------------------------------------ tools: assets
CACHE_DIR = os.path.join(ROOT, "work", "device", "cache")

@mcp.tool()
def unpack_cache(src: str = "", out: str = "", manifest: str = "") -> dict:
    """Unpack cached bundles (16-byte header + LZ4 block) into work/assets, renamed via manifest md5."""
    src = src or os.path.join(CACHE_DIR, "raw")
    out = out or os.path.join(ROOT, "work", "assets")
    manifest = manifest or os.path.join(CACHE_DIR, "manifest.db")
    script = os.path.join(ROOT, "tools", "unpack_cache.py")
    p = subprocess.run([sys.executable, "-I", script, src, out, "--manifest", manifest],
                       capture_output=True, text=True, timeout=3600)
    return {"ok": p.returncode == 0, "out": p.stdout[-4000:], "err": p.stderr[-2000:]}

@mcp.tool()
def manifest_search(query: str = "", limit: int = 50) -> list[dict]:
    """Search the manifest DB (name/category) for downloadable assets."""
    import sqlite3
    db = os.path.join(CACHE_DIR, "manifest.db")
    con = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
    rows = con.execute(
        "select name, hash, category, size from manifests "
        "where name like ? or category like ? order by name limit ?",
        (f"%{query}%", f"%{query}%", limit))
    return [{"name": n, "hash": h, "category": c, "size": s} for n, h, c, s in rows]

@mcp.tool()
def export_assets(src: str = "", out: str = "", jobs: int = 6) -> dict:
    """Export unpacked bundles (work/assets) to PNG/TextAsset/WAV under work/export."""
    src = src or os.path.join(ROOT, "work", "assets")
    out = out or os.path.join(ROOT, "work", "export")
    script = os.path.join(ROOT, "tools", "export_assets.py")
    p = subprocess.run([sys.executable, "-I", script, src, out, "--jobs", str(jobs)],
                       capture_output=True, text=True, timeout=7200)
    return {"ok": p.returncode == 0, "out": p.stdout[-4000:], "err": p.stderr[-2000:]}

@mcp.tool()
def decrypt_asset(path: str, out: str = "") -> dict:
    """Decrypt/unpack one asset: 16B header+LZ4 -> UnityFS, ACB/DB passthrough.

    `path` may be a device path (pulled first) or a local file.
    """
    src = path
    if not os.path.exists(src):
        dest = os.path.join(OUT_DIR, os.path.basename(path.rstrip("/")))
        r = _adb("pull", path, dest, timeout=1800)
        if not r["ok"]:
            return {"error": r["err"] or "pull failed", "path": path}
        src = dest
    if not out:
        out = os.path.join(CACHE_DIR, "decrypted",
                           os.path.splitext(os.path.basename(src))[0] + ".unity3d")
    script = os.path.join(ROOT, "tools", "decrypt.py")
    p = subprocess.run([sys.executable, "-I", script, src, out],
                       capture_output=True, text=True, timeout=600)
    return {"ok": p.returncode == 0, "source": src, "out": out,
            "log": (p.stdout + p.stderr).strip()[-2000:]}

# ------------------------------------------------------------------ live layer
try:
    from idol_live import register as _register_live
    _register_live(mcp, ROOT, PACKAGE, _adb, _serial)
except Exception as _live_err:  # frida not installed -> offline-only server
    print(f"live layer unavailable: {_live_err}", file=sys.stderr)

if __name__ == "__main__":
    if "--selftest" in sys.argv:
        print(json.dumps(status(), indent=2))
    else:
        mcp.run()
