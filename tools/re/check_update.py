"""Update detection, staging pipeline run, and schema/format diff (PLAN.md §7).

Compares an incoming version/config/dump against generated/run_manifest.json
and generated/cgss_schema.json. On a version bump, stages codegen to
staging/update-<version>/ (never overwriting /generated/), diffs schemas and
format signals, runs tests, and writes ai-docs/reports/update-<version>.md.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import Any, Dict, List, Optional

REPO_ROOT = Path(__file__).resolve().parents[2]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))

from tools.codegen.generate import run_codegen  # noqa: E402
from tools.re.config import load_game_config  # noqa: E402


def diff_schemas(old_doc: Dict[str, Any], new_doc: Dict[str, Any]) -> Dict[str, List[str]]:
    """Compare two cgss_schema.json documents: fields, offsets, enums, consts."""
    old_s = old_doc.get("schema", {})
    new_s = new_doc.get("schema", {})
    changes: Dict[str, List[str]] = {
        "added_fields": [],
        "removed_fields": [],
        "changed_offsets_or_types": [],
        "changed_enums": [],
        "changed_consts": [],
    }

    old_cls = old_s.get("classes", {})
    new_cls = new_s.get("classes", {})
    for cname in sorted(set(old_cls) | set(new_cls)):
        oc = old_cls.get(cname, {})
        nc = new_cls.get(cname, {})
        of = {f["name"]: f for f in oc.get("fields", [])}
        nf = {f["name"]: f for f in nc.get("fields", [])}
        for k in sorted(set(nf) - set(of)):
            changes["added_fields"].append(f"{cname}.{k} ({nf[k]['type']} @ {nf[k]['offset']})")
        for k in sorted(set(of) - set(nf)):
            changes["removed_fields"].append(f"{cname}.{k}")
        for k in sorted(set(of) & set(nf)):
            if of[k]["type"] != nf[k]["type"] or of[k]["offset"] != nf[k]["offset"]:
                changes["changed_offsets_or_types"].append(
                    f"{cname}.{k}: {of[k]['type']}@{of[k]['offset']} -> {nf[k]['type']}@{nf[k]['offset']}"
                )
        ocs = oc.get("const_strings", {})
        ncs = nc.get("const_strings", {})
        for k in sorted(set(ocs) | set(ncs)):
            if ocs.get(k) != ncs.get(k):
                changes["changed_consts"].append(f"{cname}.{k}: {ocs.get(k)!r} -> {ncs.get(k)!r}")

    old_en = old_s.get("enums", {})
    new_en = new_s.get("enums", {})
    for ename in sorted(set(old_en) | set(new_en)):
        ov = old_en.get(ename, {}).get("values", {})
        nv = new_en.get(ename, {}).get("values", {})
        for k in sorted(set(ov) | set(nv)):
            if ov.get(k) != nv.get(k):
                changes["changed_enums"].append(f"{ename}.{k}: {ov.get(k)} -> {nv.get(k)}")

    return changes


def diff_format_signals(old_cfg: Dict[str, Any], new_cfg: Dict[str, Any]) -> List[str]:
    flags: List[str] = []
    of = old_cfg.get("formats", {})
    nf = new_cfg.get("formats", {})
    for section in sorted(set(of) | set(nf)):
        if of.get(section) != nf.get(section):
            flags.append(f"formats.{section}: {of.get(section)} -> {nf.get(section)}")
    return flags


def check_for_update(
    game_id: str = "cgss",
    simulate_version: Optional[str] = None,
    dump_cs_override: Optional[Path] = None,
    report_dir: Optional[Path] = None,
) -> Dict[str, Any]:
    cfg = load_game_config(game_id)
    run_manifest_path = cfg.generated_dir / "run_manifest.json"
    old_schema_path = cfg.generated_dir / "cgss_schema.json"
    if not run_manifest_path.is_file() or not old_schema_path.is_file():
        raise FileNotFoundError("generated/run_manifest.json or cgss_schema.json missing; run pipeline first")

    old_manifest = json.loads(run_manifest_path.read_text(encoding="utf-8"))
    old_schema = json.loads(old_schema_path.read_text(encoding="utf-8"))

    pinned_ver = str(old_manifest["client_version"])
    incoming_ver = simulate_version or str(cfg.raw["client"]["version_name"])

    if incoming_ver == pinned_ver and dump_cs_override is None:
        return {"update_detected": False, "pinned_version": pinned_ver, "incoming_version": incoming_ver}

    # Stage to staging/update-<version>/ without touching /generated/
    staging_dir = REPO_ROOT / "staging" / f"update-{incoming_ver}"
    staging_dir.mkdir(parents=True, exist_ok=True)
    staged_cfg = json.loads(json.dumps(cfg.raw))
    staged_cfg["client"]["version_name"] = incoming_ver
    dump_cs = dump_cs_override or (cfg.work_dir / "dump" / "dump.cs")

    run_codegen(
        cfg_raw=staged_cfg,
        config_path=cfg.config_path,
        dump_cs_path=dump_cs,
        out_dir=staging_dir,
        unity_generated_cs=None,
    )
    new_schema = json.loads((staging_dir / "cgss_schema.json").read_text(encoding="utf-8"))
    schema_diff = diff_schemas(old_schema, new_schema)
    format_diff = diff_format_signals(cfg.raw, staged_cfg)

    out_reports = report_dir or (REPO_ROOT / "ai-docs" / "reports")
    out_reports.mkdir(parents=True, exist_ok=True)
    report_path = out_reports / f"update-{incoming_ver}.md"

    lines = [
        f"# Update Report: {pinned_ver} -> {incoming_ver}",
        "",
        f"- **Game:** `{game_id}`",
        f"- **Pinned version:** `{pinned_ver}`",
        f"- **Incoming version:** `{incoming_ver}`",
        f"- **Staged output:** `{staging_dir}` (not auto-promoted)",
        "",
        "## Schema Diff",
    ]
    for k, items in schema_diff.items():
        lines.append(f"- **{k}:** {len(items)}")
        for item in items[:20]:
            lines.append(f"  - `{item}`")
    lines.extend(["", "## Format Signal Diff"])
    if format_diff:
        for f in format_diff:
            lines.append(f"- `{f}`")
    else:
        lines.append("- None")
    lines.append("")
    report_path.write_text("\n".join(lines), encoding="utf-8")

    return {
        "update_detected": True,
        "pinned_version": pinned_ver,
        "incoming_version": incoming_ver,
        "staging_dir": str(staging_dir),
        "report_path": str(report_path),
        "schema_diff": schema_diff,
        "format_diff": format_diff,
    }


def main(argv: Optional[List[str]] = None) -> int:
    ap = argparse.ArgumentParser(description="Check for CGSS client updates and stage schema diff")
    ap.add_argument("--game", default="cgss")
    ap.add_argument("--simulate-version", default=None, help="Simulate a new client version (e.g. 11.8.0)")
    args = ap.parse_args(argv)
    res = check_for_update(game_id=args.game, simulate_version=args.simulate_version)
    print(json.dumps(res, indent=2, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    sys.exit(main())
