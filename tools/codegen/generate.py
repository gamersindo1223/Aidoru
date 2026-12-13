"""Deterministic code generator from IL2CPP dump output + games/<game>.yaml.

Produces:
  - generated/cgss_schema.json
  - generated/cgss_generated.py
  - generated/CgssGenerated.cs (and syncs to Unity Assets/Scripts/Generated/)

Never hand-edit generated outputs; re-run `python -I tools/re/run.py --game cgss --stage codegen`.
"""
from __future__ import annotations

import hashlib
import json
import keyword
import re
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

GENERATOR_VERSION = "1.0.0"

_NS_RE = re.compile(r"^// Namespace:\s*(.*)$")
_TYPE_RE = re.compile(
    r"^(?:public|private|internal|protected|static|sealed|abstract|\s)*"
    r"\b(class|struct|enum)\s+([A-Za-z0-9_.<>]+)"
    r"(?:\s*:\s*[^/]+)?\s*//\s*TypeDefIndex:\s*(\d+)\s*$"
)
_CONST_STR_RE = re.compile(
    r'^\s*(?:public|private|internal|protected)\s+const\s+string\s+([A-Za-z0-9_]+)\s*=\s*"([^"]*)"\s*;'
)
_CONST_NUM_RE = re.compile(
    r"^\s*(?:public|private|internal|protected)\s+const\s+([A-Za-z0-9_.]+)\s+([A-Za-z0-9_]+)\s*=\s*(-?(?:0x[0-9A-Fa-f]+|\d+))\s*;"
)
_FIELD_OFFSET_RE = re.compile(
    r"^\s*(?:public|private|internal|protected|static|readonly|\s)+\s*([A-Za-z0-9_.<>\[\], ]+?)\s+([A-Za-z0-9_<>]+)\s*;\s*//\s*(0x[0-9A-Fa-f]+)\s*$"
)
_RVA_RE = re.compile(
    r"^\s*//\s*RVA:\s*(0x[0-9A-Fa-f]+|-1)\s+Offset:\s*(0x[0-9A-Fa-f]+|-1)\s+VA:\s*(0x[0-9A-Fa-f]+|-1)"
)
_METHOD_RE = re.compile(
    r"^\s*(?:public|private|internal|protected|static|virtual|override|abstract|extern|sealed|\s)+"
    r"([A-Za-z0-9_.<>\[\],]+)\s+([A-Za-z0-9_.<>]+)\s*\((.*)\)\s*\{\s*\}"
)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def extract_dump_schema(dump_cs_path: Path, target_classes: List[str], target_enums: List[str]) -> Dict[str, Any]:
    """Single-pass parser over Il2CppDumper dump.cs for configured target types."""
    if not dump_cs_path.is_file():
        raise FileNotFoundError(f"dump.cs not found at {dump_cs_path}")

    wanted_classes = set(target_classes)
    wanted_enums = set(target_enums)

    classes_out: Dict[str, Any] = {}
    enums_out: Dict[str, Any] = {}

    namespace = ""
    current_kind: Optional[str] = None
    current_key: Optional[str] = None
    brace_depth = 0
    pending_rva: Optional[Tuple[str, str, str]] = None
    total_types_seen = 0

    with dump_cs_path.open("r", encoding="utf-8", errors="replace") as handle:
        for line in handle:
            ns_match = _NS_RE.match(line)
            if ns_match and current_key is None:
                namespace = ns_match.group(1).strip()
                continue

            if current_key is None:
                t_match = _TYPE_RE.match(line)
                if not t_match:
                    continue
                total_types_seen += 1
                kind, raw_name, typedef_str = t_match.groups()
                typedef_idx = int(typedef_str)
                full_name = f"{namespace}.{raw_name}" if namespace else raw_name

                match_name: Optional[str] = None
                if kind in ("class", "struct"):
                    if full_name in wanted_classes:
                        match_name = full_name
                    elif raw_name in wanted_classes:
                        match_name = raw_name
                    if match_name:
                        current_kind = "class"
                        current_key = match_name
                        brace_depth = line.count("{") - line.count("}")
                        classes_out[current_key] = {
                            "full_name": full_name,
                            "short_name": raw_name,
                            "namespace": namespace,
                            "typedef_index": typedef_idx,
                            "const_strings": {},
                            "const_numbers": {},
                            "fields": [],
                            "methods": [],
                        }
                elif kind == "enum":
                    if full_name in wanted_enums:
                        match_name = full_name
                    elif raw_name in wanted_enums:
                        match_name = raw_name
                    if match_name:
                        current_kind = "enum"
                        current_key = match_name
                        brace_depth = line.count("{") - line.count("}")
                        enums_out[current_key] = {
                            "full_name": full_name,
                            "short_name": raw_name,
                            "namespace": namespace,
                            "typedef_index": typedef_idx,
                            "values": {},
                        }
                continue

            # Inside a matched type body
            brace_depth += line.count("{") - line.count("}")
            if current_kind == "enum":
                c_match = _CONST_NUM_RE.match(line)
                if c_match:
                    _etype, member_name, raw_val = c_match.groups()
                    enums_out[current_key]["values"][member_name] = int(raw_val, 0)
            elif current_kind == "class":
                cs_match = _CONST_STR_RE.match(line)
                if cs_match:
                    k, v = cs_match.groups()
                    classes_out[current_key]["const_strings"][k] = v
                else:
                    cn_match = _CONST_NUM_RE.match(line)
                    if cn_match:
                        _ctype, k, raw_v = cn_match.groups()
                        classes_out[current_key]["const_numbers"][k] = int(raw_v, 0)
                    else:
                        f_match = _FIELD_OFFSET_RE.match(line)
                        if f_match:
                            ftype, fname, foff = f_match.groups()
                            classes_out[current_key]["fields"].append(
                                {"name": fname, "type": ftype.strip(), "offset": foff}
                            )
                        else:
                            r_match = _RVA_RE.match(line)
                            if r_match:
                                pending_rva = r_match.groups()
                            elif pending_rva is not None:
                                m_match = _METHOD_RE.match(line)
                                if m_match:
                                    ret_type, m_name, params = m_match.groups()
                                    classes_out[current_key]["methods"].append(
                                        {
                                            "name": m_name,
                                            "return_type": ret_type,
                                            "params": params,
                                            "rva": pending_rva[0],
                                            "file_offset": pending_rva[1],
                                        }
                                    )
                                    pending_rva = None

            if brace_depth <= 0 and "}" in line:
                current_kind = None
                current_key = None
                pending_rva = None

    missing_classes = sorted(wanted_classes - set(classes_out.keys()))
    missing_enums = sorted(wanted_enums - set(enums_out.keys()))
    if missing_classes or missing_enums:
        raise ValueError(
            f"dump.cs missing configured codegen targets: classes={missing_classes}, enums={missing_enums}"
        )

    return {
        "total_types_scanned": total_types_seen,
        "classes": classes_out,
        "enums": enums_out,
    }


def _cs_ident(name: str) -> str:
    cleaned = re.sub(r"[^A-Za-z0-9_]", "_", name)
    if cleaned and cleaned[0].isdigit():
        cleaned = "_" + cleaned
    return cleaned


def _py_ident(name: str) -> str:
    cleaned = _cs_ident(name)
    return cleaned + "_" if keyword.iskeyword(cleaned) else cleaned


def _cs_escape(text: str) -> str:
    return (
        text.replace("\\", "\\\\")
        .replace('"', '\\"')
        .replace("\0", "\\0")
        .replace("\r", "\\r")
        .replace("\n", "\\n")
    )


def render_python_module(meta: Dict[str, Any], cfg: Dict[str, Any], schema: Dict[str, Any]) -> str:
    lines: List[str] = [
        "# AUTO-GENERATED BY tools/codegen/generate.py — DO NOT EDIT BY HAND.",
        f"# Generator-Version: {meta['generator_version']}",
        f"# Source-Dump-SHA256: {meta['source_dump_sha256']}",
        f"# Config-SHA256: {meta['config_sha256']}",
        f"# Source-Timestamp: {meta['source_timestamp']}",
        '"""Generated CGSS constants, enums, bundle templates, and IL2CPP schema."""',
        "from enum import IntEnum",
        "",
        f"GAME_ID = {cfg['game']['id']!r}",
        f"PACKAGE_ID = {cfg['game']['package_id']!r}",
        f"CLIENT_VERSION = {cfg['client']['version_name']!r}",
        f"CLIENT_VERSION_CODE = {int(cfg['client']['version_code'])}",
        f"ENGINE_VERSION = {cfg['game']['engine_version']!r}",
        f"IL2CPP_RVA_FILE_BIAS = 0x{int(cfg['client']['il2cpp_rva_file_bias']):X}",
        "",
        f"CDN_URL_TEMPLATE = {cfg['cdn']['url_template']!r}",
        f"CDN_HEADERS = {json.dumps(cfg['cdn']['headers'], sort_keys=True)}",
        f"CDN_ASSET_CLASSES = {json.dumps(cfg['cdn']['asset_classes'], sort_keys=True)}",
        f"CDN_DEFAULT_ASSET_CLASS = {cfg['cdn']['default_asset_class']!r}",
        "",
        f"FORMATS = {repr(cfg['formats'])}",
        f"SKELETON = {repr(cfg['skeleton'])}",
        f"BUNDLES = {repr(cfg['bundles'])}",
        f"SHADERS = {repr(cfg['shaders'])}",
        f"WEB_PREVIEW = {repr(cfg.get('web_preview', {}))}",
        f"CACHE_CONFIG = {repr(cfg['cache'])}",
        "",
    ]

    for enum_key in sorted(schema["enums"].keys()):
        enum_info = schema["enums"][enum_key]
        py_name = _py_ident(enum_info["short_name"].replace(".", "_"))
        lines.append(f"class {py_name}(IntEnum):")
        lines.append(f'    """TypeDefIndex: {enum_info["typedef_index"]} ({enum_info["full_name"]})"""')
        if not enum_info["values"]:
            lines.append("    pass")
        else:
            for member, val in enum_info["values"].items():
                lines.append(f"    {_py_ident(member)} = {val}")
        lines.append("")

    plat_consts = schema["classes"].get("Plat.PlatAssetBundleName", {}).get("const_strings", {})
    stage_consts = schema["classes"].get("Stage.StageAssetBundleName", {}).get("const_strings", {})
    lines.append(f"PLAT_BUNDLE_TEMPLATES = {json.dumps(plat_consts, indent=2, sort_keys=True)}")
    lines.append("")
    lines.append(f"STAGE_BUNDLE_TEMPLATES = {json.dumps(stage_consts, indent=2, sort_keys=True)}")
    lines.append("")
    return "\n".join(lines)


def render_csharp_module(meta: Dict[str, Any], cfg: Dict[str, Any], schema: Dict[str, Any]) -> str:
    fmt = cfg["formats"]
    skel = cfg["skeleton"]
    bun = cfg["bundles"]
    shd = cfg["shaders"]
    cch = cfg["cache"]

    lines: List[str] = [
        "// AUTO-GENERATED BY tools/codegen/generate.py — DO NOT EDIT BY HAND.",
        f"// Generator-Version: {meta['generator_version']}",
        f"// Source-Dump-SHA256: {meta['source_dump_sha256']}",
        f"// Config-SHA256: {meta['config_sha256']}",
        f"// Source-Timestamp: {meta['source_timestamp']}",
        "",
        "namespace CGSSViewer.Generated",
        "{",
        "    public static class CgssClientInfo",
        "    {",
        f'        public const string GameId = "{_cs_escape(cfg["game"]["id"])}";',
        f'        public const string PackageId = "{_cs_escape(cfg["game"]["package_id"])}";',
        f'        public const string ClientVersion = "{_cs_escape(cfg["client"]["version_name"])}";',
        f'        public const int ClientVersionCode = {int(cfg["client"]["version_code"])};',
        f'        public const string EngineVersion = "{_cs_escape(cfg["game"]["engine_version"])}";',
        f'        public const string SourceDumpSha256 = "{meta["source_dump_sha256"]}";',
        "    }",
        "",
        "    public static class CgssFormat",
        "    {",
        f'        public const uint Lz4ContainerMagic = {int(fmt["lz4_container"]["magic_u32_le"])}u;',
        f'        public const int Lz4ContainerHeaderSize = {int(fmt["lz4_container"]["header_size"])};',
        f'        public const uint Lz4ContainerMethodRaw = {int(fmt["lz4_container"]["method_lz4_raw"])}u;',
        f'        public const string UnityFsSignature = "{_cs_escape(fmt["unityfs"]["signature"])}";',
        f'        public const int AndroidTargetPlatform = {int(fmt["unityfs"]["android_target_platform"])};',
        f'        public const int StandaloneWin64TargetPlatform = {int(fmt["unityfs"]["standalone_win64_target_platform"])};',
        f'        public const uint ArchiveBlocksAtEndFlag = 0x{int(fmt["unityfs"]["archive_blocks_at_end_flag"]):X}u;',
        f'        public const uint ArchiveBlockAlignFlag = 0x{int(fmt["unityfs"]["archive_block_align_flag"]):X}u;',
        f'        public const int SerializedClassTexture2D = {int(fmt["unityfs"]["serialized_class_texture2d"])};',
        f'        public const string BundleIndexMagic = "{_cs_escape(fmt["bundle_index"]["magic"])}";',
        f'        public const ushort BundleIndexVersion = {int(fmt["bundle_index"]["version"])};',
        f'        public const string LabelIndexMagic = "{_cs_escape(fmt["label_index"]["magic"])}";',
        f'        public const uint LabelIndexVersion = {int(fmt["label_index"]["version"])}u;',
        f'        public const int StoryCommandHeaderBytes = {int(fmt["story_script"]["command_header_bytes"])};',
        f'        public const int StoryArgLenBytes = {int(fmt["story_script"]["arg_len_bytes"])};',
        f'        public const int StoryXorStride = {int(fmt["story_script"]["xor_stride"])};',
        f'        public const byte StoryXorMask = 0x{int(fmt["story_script"]["xor_mask"]):02X};',
        f'        public const string CriUtfMagic = "{_cs_escape(fmt["cri_audio"]["utf_magic"])}";',
        f'        public const string CriAfs2Magic = "{_cs_escape(fmt["cri_audio"]["afs2_magic"])}";',
        f'        public const string CriHcaMagic = "{_cs_escape(fmt["cri_audio"]["hca_magic"])}";',
        f'        public const ushort CriDefaultSubkey = {int(fmt["cri_audio"]["default_subkey"])};',
        f'        public const ulong CriHcaKey = {int(fmt["cri_audio"].get("hca_key", 0))}UL;',
        "    }",
        "",
        "    public static class CgssSkeleton",
        "    {",
        f'        public const string NeckBone = "{_cs_escape(skel["neck_bone"])}";',
        f'        public const string HeadBone = "{_cs_escape(skel["head_bone"])}";',
        f'        public const string DefaultAttachBone = "{_cs_escape(skel["default_attach_bone"])}";',
        "        public static readonly string[] EyeBones = new string[]",
        "        {",
    ]
    for eb in skel["eye_bones"]:
        lines.append(f'            "{_cs_escape(eb)}",')
    lines.extend(
        [
            "        };",
            "        public static readonly string[] AttachBones = new string[]",
            "        {",
        ]
    )
    for ab in skel["attach_bones"]:
        lines.append(f'            "{_cs_escape(ab)}",')
    lines.extend(
        [
            "        };",
            "    }",
            "",
            "    public static class CgssBundles",
            "    {",
        ]
    )
    for k, v in sorted(bun.items()):
        prop = "".join(part.capitalize() for part in k.split("_"))
        lines.append(f'        public const string {prop} = "{_cs_escape(str(v))}";')
    lines.extend(
        [
            "    }",
            "",
            "    public static class CgssShaders",
            "    {",
            f'        public const string UnlitOpaque = "{_cs_escape(shd["unlit_opaque"])}";',
            f'        public const string UnlitTransparent = "{_cs_escape(shd["unlit_transparent"])}";',
            f'        public const string SpritesDefault = "{_cs_escape(shd["sprites_default"])}";',
            "    }",
            "",
            "    public static class CgssCacheConfig",
            "    {",
            f'        public const string PipelineVersion = "{_cs_escape(str(cch["pipeline_version"]))}";',
            f'        public const string DiskCacheSubdir = "{_cs_escape(str(cch["disk_cache_subdir"]))}";',
            f'        public const int DiskCacheMaxMb = {int(cch["disk_cache_max_mb"])};',
            f'        public const int MemoryLruEntries = {int(cch["memory_lru_entries"])};',
            f'        public const int StreamThresholdBytes = {int(cch["stream_threshold_bytes"])};',
            "    }",
            "",
        ]
    )

    for enum_key in sorted(schema["enums"].keys()):
        enum_info = schema["enums"][enum_key]
        short = enum_info["short_name"]
        cs_name = "Cgss" + _cs_ident(short.replace(".", "_"))
        lines.append(f"    /// <summary>Generated from {enum_info['full_name']} (TypeDefIndex: {enum_info['typedef_index']}).</summary>")
        lines.append(f"    public enum {cs_name} : int")
        lines.append("    {")
        seen_names = set()
        for member, val in enum_info["values"].items():
            ident = _cs_ident(member)
            if ident in seen_names:
                continue
            seen_names.add(ident)
            lines.append(f"        {ident} = {val},")
        lines.append("    }")
        lines.append("")

    for cls_key, out_cls_name in (
        ("Plat.PlatAssetBundleName", "PlatBundleTemplates"),
        ("Stage.StageAssetBundleName", "StageBundleTemplates"),
    ):
        consts = schema["classes"].get(cls_key, {}).get("const_strings", {})
        tdef = schema["classes"].get(cls_key, {}).get("typedef_index", -1)
        lines.append(f"    /// <summary>Generated from {cls_key} (TypeDefIndex: {tdef}).</summary>")
        lines.append(f"    public static class {out_cls_name}")
        lines.append("    {")
        for k, v in sorted(consts.items()):
            lines.append(f'        public const string {_cs_ident(k)} = "{_cs_escape(v)}";')
        lines.append("    }")
        lines.append("")

    lines.append("}")
    lines.append("")
    return "\n".join(lines)


def run_codegen(
    cfg_raw: Dict[str, Any],
    config_path: Path,
    dump_cs_path: Path,
    out_dir: Path,
    unity_generated_cs: Optional[Path] = None,
) -> Dict[str, str]:
    """Generate schema JSON, Python module, and C# definitions deterministically."""
    dump_hash = sha256_file(dump_cs_path)
    cfg_hash = sha256_file(config_path)

    schema = extract_dump_schema(
        dump_cs_path=dump_cs_path,
        target_classes=list(cfg_raw["codegen_targets"]["classes"]),
        target_enums=list(cfg_raw["codegen_targets"]["enums"]),
    )

    # Deterministic provenance timestamp derived from pinned client version (byte-identical across runs)
    source_timestamp = f"client-{cfg_raw['client']['version_name']}-build-{cfg_raw['client']['version_code']}"
    meta = {
        "generator_version": GENERATOR_VERSION,
        "source_dump_sha256": dump_hash,
        "config_sha256": cfg_hash,
        "source_timestamp": source_timestamp,
        "game_id": cfg_raw["game"]["id"],
        "client_version": cfg_raw["client"]["version_name"],
        "client_version_code": int(cfg_raw["client"]["version_code"]),
    }

    out_dir.mkdir(parents=True, exist_ok=True)
    schema_doc = {"metadata": meta, "schema": schema}

    schema_json_path = out_dir / "cgss_schema.json"
    py_path = out_dir / "cgss_generated.py"
    cs_path = out_dir / "CgssGenerated.cs"

    schema_bytes = (json.dumps(schema_doc, indent=2, sort_keys=True, ensure_ascii=False) + "\n").encode("utf-8")
    py_bytes = render_python_module(meta, cfg_raw, schema).encode("utf-8")
    cs_bytes = render_csharp_module(meta, cfg_raw, schema).encode("utf-8")

    schema_json_path.write_bytes(schema_bytes)
    py_path.write_bytes(py_bytes)
    cs_path.write_bytes(cs_bytes)
    (out_dir / "__init__.py").write_bytes(b'"""Generated CGSS definitions."""\n')

    if unity_generated_cs is not None:
        unity_generated_cs.parent.mkdir(parents=True, exist_ok=True)
        unity_generated_cs.write_bytes(cs_bytes)

    return {
        "cgss_schema.json": hashlib.sha256(schema_bytes).hexdigest(),
        "cgss_generated.py": hashlib.sha256(py_bytes).hexdigest(),
        "CgssGenerated.cs": hashlib.sha256(cs_bytes).hexdigest(),
    }
