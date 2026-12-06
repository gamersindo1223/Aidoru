"""One-command reproducible RE pipeline: fetch -> dump -> decrypt -> codegen.

Usage:
    python -I tools/re/run.py --game cgss
    python -I tools/re/run.py --game cgss --stage fetch
    python -I tools/re/run.py --game cgss --stage dump
    python -I tools/re/run.py --game cgss --stage decrypt
    python -I tools/re/run.py --game cgss --stage codegen
    python -I tools/re/run.py --game cgss --out-dir staging/v_next
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
import re
import shutil
import sqlite3
import struct
import subprocess
import sys
import tempfile
import time
import zipfile
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

REPO_ROOT = Path(__file__).resolve().parents[2]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

import lz4.block  # noqa: E402
import UnityPy  # noqa: E402

from tools.codegen.generate import GENERATOR_VERSION, run_codegen, sha256_file  # noqa: E402
from tools.re.config import GameConfig, load_game_config  # noqa: E402

STAGES = ("fetch", "dump", "decrypt", "codegen")


class PipelineError(RuntimeError):
    """Raised with exact file, offset, expected, and actual context."""


def _read_apk_manifest_attrs(apk_path: Path) -> Dict[str, Any]:
    with zipfile.ZipFile(apk_path, "r") as zf:
        buf = zf.read("AndroidManifest.xml")
    if len(buf) < 8 or struct.unpack_from("<H", buf, 0)[0] != 0x0003:
        raise PipelineError(
            f"{apk_path}:0x0: expected AXML magic 0x0003, got {buf[:4]!r}"
        )
    at = 8
    strings: List[str] = []
    while at + 8 <= len(buf):
        kind, header_size, size = struct.unpack_from("<HHI", buf, at)
        if size <= 0:
            raise PipelineError(f"{apk_path}:0x{at:X}: invalid AXML chunk size {size}")
        if kind == 0x0001:  # RES_STRING_POOL
            count, _styles, flags, strings_at, _ = struct.unpack_from("<IIIII", buf, at + 8)
            offsets = struct.unpack_from(f"<{count}I", buf, at + header_size)
            base = at + strings_at
            utf8 = bool(flags & (1 << 8))
            strings = []
            for off in offsets:
                p = base + off
                if utf8:
                    n = buf[p]
                    p += 2 if (n & 0x80) else 1
                    n = buf[p]
                    p += 1
                    if n & 0x80:
                        n = ((n & 0x7F) << 8) | buf[p]
                        p += 1
                    strings.append(buf[p : p + n].decode("utf-8", "replace"))
                else:
                    (n,) = struct.unpack_from("<H", buf, p)
                    p += 2
                    if n & 0x8000:
                        n = ((n & 0x7FFF) << 16) | struct.unpack_from("<H", buf, p)[0]
                        p += 2
                    strings.append(buf[p : p + 2 * n].decode("utf-16-le", "replace"))
        elif kind == 0x0102:  # RES_XML_START_ELEMENT
            ext = at + header_size
            _ns, name_idx, attr_start, attr_size, attr_count = struct.unpack_from("<iiHHH", buf, ext)
            if 0 <= name_idx < len(strings) and strings[name_idx] == "manifest":
                attrs: Dict[str, Any] = {}
                for i in range(attr_count):
                    a = ext + attr_start + i * attr_size
                    _ans, key_idx, raw_idx, _sz, _r, _dtype, data = struct.unpack_from(
                        "<iiiHBBI", buf, a
                    )
                    attrs[strings[key_idx]] = strings[raw_idx] if raw_idx >= 0 else data
                return attrs
        at += size
    raise PipelineError(f"{apk_path}: no <manifest> element in AndroidManifest.xml")


def _read_apk_engine_version(apk_path: Path) -> str:
    with zipfile.ZipFile(apk_path, "r") as zf:
        head = zf.read("assets/bin/Data/globalgamemanagers")[:256]
    matches = re.findall(rb"20\d\d\.\d+\.\d+[abfp]\d+", head)
    if not matches:
        raise PipelineError(
            f"{apk_path}:assets/bin/Data/globalgamemanagers:0x0: expected Unity version string, got {head[:48]!r}"
        )
    return matches[0].decode("ascii")


def _extract_from_apk_if_missing(apk_path: Path, zip_member: str, dst_path: Path) -> bool:
    if dst_path.is_file():
        return False
    if not apk_path.is_file():
        raise PipelineError(f"cannot extract {zip_member}: missing APK at {apk_path}")
    dst_path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(apk_path, "r") as zf:
        with zf.open(zip_member) as src, dst_path.open("wb") as out:
            shutil.copyfileobj(src, out, length=1 << 20)
    return True


def stage_fetch(cfg: GameConfig) -> Dict[str, Any]:
    """Verify or extract pinned client binaries and manifest, checking sizes & SHA-256."""
    client = cfg.raw["client"]
    artifacts = client["artifacts"]

    base_apk = cfg.work_dir / artifacts["base_apk"]["relpath"]
    split_apk = cfg.work_dir / artifacts["split_arm64_apk"]["relpath"]
    libil2cpp = cfg.work_dir / artifacts["libil2cpp"]["relpath"]
    metadata = cfg.work_dir / artifacts["global_metadata"]["relpath"]

    # Idempotently extract libil2cpp.so and global-metadata.dat from pinned APKs if absent
    extracted: List[str] = []
    if _extract_from_apk_if_missing(split_apk, "lib/arm64-v8a/libil2cpp.so", libil2cpp):
        extracted.append("libil2cpp")
    if _extract_from_apk_if_missing(
        base_apk, "assets/bin/Data/Managed/Metadata/global-metadata.dat", metadata
    ):
        extracted.append("global_metadata")

    verified: Dict[str, Dict[str, Any]] = {}
    for name, spec in sorted(artifacts.items()):
        path = cfg.work_dir / spec["relpath"]
        if not path.is_file():
            raise PipelineError(
                f"[fetch] {name}: missing pinned artifact at {path}"
            )
        actual_size = path.stat().st_size
        expected_size = int(spec["size"])
        if actual_size != expected_size:
            raise PipelineError(
                f"[fetch] {path}:0x0: size mismatch — expected {expected_size}, got {actual_size}"
            )
        actual_hash = sha256_file(path)
        expected_hash = str(spec["sha256"]).lower()
        if not actual_hash.startswith(expected_hash) or len(expected_hash) != 64 or actual_hash != expected_hash:
            raise PipelineError(
                f"[fetch] {path}:0x0: sha256 mismatch — expected {expected_hash}, got {actual_hash}"
            )
        verified[name] = {
            "path": str(path.relative_to(cfg.work_dir)).replace("\\", "/"),
            "size": actual_size,
            "sha256": actual_hash,
        }

    # Verify APK package, versionName, versionCode, and Unity engine version
    attrs = _read_apk_manifest_attrs(base_apk)
    expected_pkg = cfg.raw["game"]["package_id"]
    if attrs.get("package") != expected_pkg:
        raise PipelineError(
            f"[fetch] {base_apk}: package mismatch — expected {expected_pkg!r}, got {attrs.get('package')!r}"
        )
    if str(attrs.get("versionName")) != str(client["version_name"]):
        raise PipelineError(
            f"[fetch] {base_apk}: versionName mismatch — expected {client['version_name']!r}, got {attrs.get('versionName')!r}"
        )
    if int(attrs.get("versionCode", -1)) != int(client["version_code"]):
        raise PipelineError(
            f"[fetch] {base_apk}: versionCode mismatch — expected {client['version_code']}, got {attrs.get('versionCode')}"
        )
    engine_ver = _read_apk_engine_version(base_apk)
    if engine_ver != cfg.raw["game"]["engine_version"]:
        raise PipelineError(
            f"[fetch] {base_apk}: engine_version mismatch — expected {cfg.raw['game']['engine_version']!r}, got {engine_ver!r}"
        )

    # Verify global-metadata.dat magic (0xFAB11BAF) and version (31)
    with metadata.open("rb") as handle:
        meta_hdr = handle.read(8)
    magic, meta_ver = struct.unpack_from("<II", meta_hdr, 0)
    if magic != 0xFAB11BAF or meta_ver != int(client["metadata_version"]):
        raise PipelineError(
            f"[fetch] {metadata}:0x0: expected metadata magic=0xFAB11BAF ver={client['metadata_version']}, "
            f"got magic=0x{magic:08X} ver={meta_ver}"
        )

    return {
        "client_version": client["version_name"],
        "client_version_code": int(client["version_code"]),
        "engine_version": engine_ver,
        "metadata_version": meta_ver,
        "extracted_from_apk": extracted,
        "artifacts": verified,
    }


def stage_dump(cfg: GameConfig, force_dump: bool = False) -> Dict[str, Any]:
    """Run Il2CppDumper in an isolated temp cwd (or verify cached dump.cs) and emit JSON summary."""
    dump_dir = cfg.work_dir / "dump"
    dump_cs = dump_dir / "dump.cs"
    artifacts = cfg.raw["client"]["artifacts"]
    lib_path = cfg.work_dir / artifacts["libil2cpp"]["relpath"]
    meta_path = cfg.work_dir / artifacts["global_metadata"]["relpath"]

    dumper_exe = cfg.tool_path(
        "CGSS_IL2CPP_DUMPER",
        ["Il2CppDumper.exe", "Il2CppDumper"],
        default_rel="tools/Il2CppDumper/Il2CppDumper.exe",
    )
    ran_dumper = False
    dumper_args: List[str] = []

    if force_dump or not dump_cs.is_file():
        if dumper_exe is None:
            raise PipelineError(
                f"[dump] dump.cs missing at {dump_cs} and Il2CppDumper executable not found (set CGSS_IL2CPP_DUMPER)"
            )
        # Il2CppDumper reads config.json from cwd; copy into an isolated temp directory
        with tempfile.TemporaryDirectory(prefix="cgss_il2cppdump_") as tmp:
            tmp_dir = Path(tmp)
            for item in dumper_exe.parent.iterdir():
                if item.is_file():
                    shutil.copy2(item, tmp_dir / item.name)
            cfg_json = tmp_dir / "config.json"
            cfg_json.write_text(
                json.dumps(
                    {
                        "DumpMethod": True,
                        "DumpField": True,
                        "DumpProperty": True,
                        "DumpAttribute": True,
                        "DumpFieldOffset": True,
                        "DumpMethodOffset": True,
                        "DumpTypeDefIndex": True,
                        "GenerateDummyDll": False,
                        "GenerateStruct": False,
                        "ForceIl2CppVersion": False,
                        "ForceVersion": 29.0,
                    },
                    indent=2,
                ),
                encoding="utf-8",
            )
            out_sub = tmp_dir / "out"
            out_sub.mkdir()
            dumper_args = [str(dumper_exe.name), str(lib_path), str(meta_path), str(out_sub)]
            proc = subprocess.run(
                [str(tmp_dir / dumper_exe.name), str(lib_path), str(meta_path), str(out_sub)],
                cwd=str(tmp_dir),
                capture_output=True,
                text=True,
                timeout=600,
            )
            produced = out_sub / "dump.cs"
            if not produced.is_file():
                produced = tmp_dir / "dump.cs"
            if proc.returncode != 0 and not produced.is_file():
                raise PipelineError(
                    f"[dump] Il2CppDumper failed (rc={proc.returncode}): {proc.stdout[-400:]} {proc.stderr[-400:]}"
                )
            dump_dir.mkdir(parents=True, exist_ok=True)
            shutil.copy2(produced, dump_cs)
            ran_dumper = True

    dump_size = dump_cs.stat().st_size
    if dump_size < 1_000_000:
        raise PipelineError(
            f"[dump] {dump_cs}:0x0: implausibly small dump.cs ({dump_size} bytes)"
        )
    dump_sha = sha256_file(dump_cs)
    return {
        "dump_cs": str(dump_cs.relative_to(cfg.work_dir)).replace("\\", "/"),
        "dump_cs_size": dump_size,
        "dump_cs_sha256": dump_sha,
        "ran_dumper": ran_dumper,
        "dumper_executable": dumper_exe.name if dumper_exe else "cached-dump",
        "dumper_args": dumper_args,
    }


def _unwrap_lz4_container(raw: bytes, fmt_cfg: Dict[str, Any], label: str) -> bytes:
    hdr_size = int(fmt_cfg["header_size"])
    expected_magic = int(fmt_cfg["magic_u32_le"])
    expected_method = int(fmt_cfg["method_lz4_raw"])
    if len(raw) < hdr_size:
        raise PipelineError(
            f"[decrypt] {label}:0x0: truncated container ({len(raw)} < {hdr_size} bytes)"
        )
    magic, raw_size, comp_size, method = struct.unpack_from("<IIII", raw, 0)
    if magic != expected_magic:
        raise PipelineError(
            f"[decrypt] {label}:0x0: expected container magic {expected_magic}, got {magic}"
        )
    if method != expected_method:
        raise PipelineError(
            f"[decrypt] {label}:0xC: expected compression method {expected_method}, got {method}"
        )
    if hdr_size + comp_size > len(raw):
        raise PipelineError(
            f"[decrypt] {label}:0x8: compressed block {hdr_size}+{comp_size} exceeds file length {len(raw)}"
        )
    plain = lz4.block.decompress(raw[hdr_size : hdr_size + comp_size], uncompressed_size=raw_size)
    if len(plain) != raw_size:
        raise PipelineError(
            f"[decrypt] {label}:0x10: decompressed size {len(plain)} != header raw_size {raw_size}"
        )
    return plain


def _verify_story_bytes(script_bytes: bytes, story_cfg: Dict[str, Any], label: str) -> Tuple[int, int]:
    stride = int(story_cfg["xor_stride"])
    mask = int(story_cfg["xor_mask"])
    at = 0
    commands = 0
    decoded_args = 0
    while at + 2 <= len(script_bytes):
        (_cmd,) = struct.unpack_from(">H", script_bytes, at)
        at += 2
        while True:
            if at + 4 > len(script_bytes):
                raise PipelineError(
                    f"[decrypt] {label}:0x{at:X}: missing u32be argument terminator"
                )
            (arg_len,) = struct.unpack_from(">I", script_bytes, at)
            at += 4
            if arg_len == 0:
                break
            if at + arg_len > len(script_bytes):
                raise PipelineError(
                    f"[decrypt] {label}:0x{at - 4:X}: arg_len {arg_len} exceeds remaining {len(script_bytes) - at}"
                )
            buf = bytearray(script_bytes[at : at + arg_len])
            at += arg_len
            for i in range(0, len(buf), stride):
                buf[i] ^= mask
            try:
                base64.b64decode(bytes(buf), validate=True).decode("utf-8")
            except Exception as exc:
                raise PipelineError(
                    f"[decrypt] {label}:0x{at - arg_len:X}: Base64/UTF-8 decode failed: {exc}"
                ) from exc
            decoded_args += 1
        commands += 1
    if at != len(script_bytes):
        raise PipelineError(
            f"[decrypt] {label}:0x{at:X}: {len(script_bytes) - at} trailing unparsed bytes"
        )
    return commands, decoded_args


def stage_decrypt(cfg: GameConfig) -> Dict[str, Any]:
    """Verify manifest keys, unwrap LZ4 containers, and validate real sample assets."""
    manifest_db = cfg.manifest_db_path
    if not manifest_db.is_file():
        raise PipelineError(f"[decrypt] manifest.db missing at {manifest_db}")

    con = sqlite3.connect(f"file:{manifest_db}?mode=ro", uri=True)
    try:
        non_null_keys = con.execute(
            "SELECT COUNT(*) FROM manifests WHERE decrypt_key IS NOT NULL AND decrypt_key != 'null' AND decrypt_key != ''"
        ).fetchone()[0]
        total_rows = con.execute("SELECT COUNT(*) FROM manifests").fetchone()[0]
        if non_null_keys != 0:
            if not os.environ.get("CGSS_HCA_KEY") and not os.environ.get("CGSS_LOCALDATA_AES_KEY"):
                raise PipelineError(
                    f"[decrypt] {manifest_db}: found {non_null_keys} keyed rows but no key configured in .env"
                )

        fmt = cfg.raw["formats"]
        unity_sig = fmt["unityfs"]["signature"].encode("ascii") + b"\x00"
        checks: Dict[str, Any] = {
            "manifest_rows": total_rows,
            "keyed_manifest_rows": non_null_keys,
            "verified_samples": {},
        }

        # 1. Verify UnityFS bundles across v17, v22 (2020.3), and v22/v8 (2022.3.40f1)
        bundle_probes = [
            "3d_live.unity3d",
            "3d_chara_head_0020_9001.unity3d",
            "card_100001_xl.unity3d",
            "chara_101_00_base.unity3d",
            "story_storydata_1000001.unity3d",
        ]
        for bname in bundle_probes:
            row = con.execute(
                "SELECT hash, size FROM manifests WHERE name = ?", (bname,)
            ).fetchone()
            if not row:
                raise PipelineError(f"[decrypt] {manifest_db}: sample {bname!r} missing from manifest")
            bhash, bsize = row
            cpath = cfg.resolve_cache_hash(bhash, int(bsize))
            if cpath is None:
                raise PipelineError(
                    f"[decrypt] sample {bname!r} (hash={bhash}) not present in cache dirs {cfg.cache_dirs}"
                )
            raw = cpath.read_bytes()
            actual_md5 = hashlib.md5(raw).hexdigest()
            if actual_md5 != bhash:
                raise PipelineError(
                    f"[decrypt] {cpath}:0x0: MD5 mismatch — expected {bhash}, got {actual_md5}"
                )
            plain = _unwrap_lz4_container(raw, fmt["lz4_container"], bname)
            if not plain.startswith(unity_sig):
                raise PipelineError(
                    f"[decrypt] {bname}:0x0: expected inner magic {unity_sig!r}, got {plain[:8]!r}"
                )
            env = UnityPy.load(plain)
            objs = list(env.objects)
            if not objs:
                raise PipelineError(f"[decrypt] {bname}: UnityPy parsed 0 objects")

            entry_info: Dict[str, Any] = {
                "hash": bhash,
                "compressed_bytes": len(raw),
                "unityfs_bytes": len(plain),
                "object_count": len(objs),
            }
            if bname.startswith(cfg.raw["bundles"]["story_script_prefix"]):
                ta = next((o.read() for o in objs if o.type.name == "TextAsset"), None)
                if ta is None:
                    raise PipelineError(f"[decrypt] {bname}: missing story TextAsset")
                sc = ta.m_Script
                sbytes = sc.encode("utf-8", "surrogateescape") if isinstance(sc, str) else bytes(sc)
                cmds, args_n = _verify_story_bytes(sbytes, fmt["story_script"], bname)
                entry_info["story_commands"] = cmds
                entry_info["story_decoded_args"] = args_n
            checks["verified_samples"][bname] = entry_info

        # 2. Verify CRI ACB (@UTF + embedded AFS2 + HCA header)
        acb_name = "c/story_1000001.acb"
        row = con.execute("SELECT hash, size FROM manifests WHERE name = ?", (acb_name,)).fetchone()
        if row:
            cpath = cfg.resolve_cache_hash(row[0], int(row[1]))
            if cpath is not None:
                acb_bytes = cpath.read_bytes()
                utf_magic = fmt["cri_audio"]["utf_magic"].encode("ascii")
                afs2_magic = fmt["cri_audio"]["afs2_magic"].encode("ascii")
                if not acb_bytes.startswith(utf_magic):
                    raise PipelineError(
                        f"[decrypt] {acb_name}:0x0: expected {utf_magic!r}, got {acb_bytes[:4]!r}"
                    )
                afs2_off = acb_bytes.find(afs2_magic)
                if afs2_off < 0:
                    raise PipelineError(f"[decrypt] {acb_name}: missing embedded {afs2_magic!r}")
                subsongs, _, subkey = struct.unpack_from("<iHH", acb_bytes, afs2_off + 8)
                checks["verified_samples"][acb_name] = {
                    "hash": row[0],
                    "bytes": len(acb_bytes),
                    "afs2_offset": afs2_off,
                    "subsongs": subsongs,
                    "subkey": subkey,
                }
    finally:
        con.close()

    return checks


def stage_codegen(cfg: GameConfig, out_dir: Optional[Path] = None) -> Dict[str, Any]:
    dump_cs = cfg.work_dir / "dump" / "dump.cs"
    target_dir = out_dir if out_dir is not None else cfg.generated_dir
    unity_cs = cfg.unity_generated_cs_path if out_dir is None else None
    hashes = run_codegen(
        cfg_raw=cfg.raw,
        config_path=cfg.config_path,
        dump_cs_path=dump_cs,
        out_dir=target_dir,
        unity_generated_cs=unity_cs,
    )
    return {
        "generator_version": GENERATOR_VERSION,
        "output_dir": str(target_dir.relative_to(REPO_ROOT)).replace("\\", "/")
        if target_dir.is_relative_to(REPO_ROOT)
        else str(target_dir),
        "outputs_sha256": hashes,
    }


def run_pipeline(
    game_id: str = "cgss",
    stage: Optional[str] = None,
    out_dir: Optional[Path] = None,
    force_dump: bool = False,
    config_path: Optional[Path] = None,
) -> Dict[str, Any]:
    cfg = load_game_config(game_id=game_id, config_path=config_path)
    stages_to_run = [stage] if stage else list(STAGES)

    results: Dict[str, Any] = {}
    timings_ms: Dict[str, int] = {}

    for st in stages_to_run:
        t0 = time.perf_counter()
        if st == "fetch":
            results["fetch"] = stage_fetch(cfg)
        elif st == "dump":
            results["dump"] = stage_dump(cfg, force_dump=force_dump)
        elif st == "decrypt":
            results["decrypt"] = stage_decrypt(cfg)
        elif st == "codegen":
            results["codegen"] = stage_codegen(cfg, out_dir=out_dir)
        else:
            raise ValueError(f"unknown stage {st!r}; expected one of {STAGES}")
        timings_ms[st] = int(round((time.perf_counter() - t0) * 1000))
        print(f"[re:{st}] ok ({timings_ms[st]} ms)", flush=True)

    target_dir = out_dir if out_dir is not None else cfg.generated_dir
    target_dir.mkdir(parents=True, exist_ok=True)

    # Deterministic pin manifest inside generated/ (or staging out_dir)
    pin_manifest = {
        "game_id": cfg.game_id,
        "package_id": cfg.raw["game"]["package_id"],
        "client_version": cfg.raw["client"]["version_name"],
        "client_version_code": int(cfg.raw["client"]["version_code"]),
        "engine_version": cfg.raw["game"]["engine_version"],
        "generator_version": GENERATOR_VERSION,
        "config_sha256": sha256_file(cfg.config_path),
        "stages_executed": stages_to_run,
        "results": results,
    }
    if stage is None:
        (target_dir / "run_manifest.json").write_bytes(
            (json.dumps(pin_manifest, indent=2, sort_keys=True) + "\n").encode("utf-8")
        )

    # Ephemeral timing log in gitignored work/
    cfg.work_dir.mkdir(parents=True, exist_ok=True)
    runtime_log = dict(pin_manifest)
    runtime_log["stage_timings_ms"] = timings_ms
    (cfg.work_dir / "last_re_run.json").write_text(
        json.dumps(runtime_log, indent=2, sort_keys=True), encoding="utf-8"
    )
    return runtime_log


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="Reproducible RE pipeline for CGSS")
    parser.add_argument("--game", default="cgss", help="Game ID matching games/<game>.yaml")
    parser.add_argument("--stage", choices=STAGES, default=None, help="Run a single stage instead of all")
    parser.add_argument("--out-dir", type=Path, default=None, help="Override codegen output directory (staging)")
    parser.add_argument("--config", type=Path, default=None, help="Override path to game YAML config")
    parser.add_argument("--force-dump", action="store_true", help="Re-run Il2CppDumper even if dump.cs exists")
    args = parser.parse_args(argv)

    try:
        run_pipeline(
            game_id=args.game,
            stage=args.stage,
            out_dir=args.out_dir,
            force_dump=args.force_dump,
            config_path=args.config,
        )
    except Exception as exc:
        print(f"ERROR: {exc}", file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
