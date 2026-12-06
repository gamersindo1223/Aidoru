#!/usr/bin/env python3
"""dump_master.py — discover and export CGSS master databases, offline.

The aggregated master DB has no manifest row and no stable filename: it was
saved under a content hash in the asset extraction folder. This script finds
SQLite files by their magic bytes, chooses the master DB as the candidate with
the most tables, and exports every table it finds. No file hash, table name or
column name is hardcoded.

    python -I tools/dump_master.py [--out DIR] [--root DIR ...]

Output (default viewer/Data/master):
    master.sqlite          verbatim copy of the discovered master DB
    master_manifest.json   source, checksum, table/column/row inventory
    tables/<table>.json    all rows of each table, as JSON arrays
    labels.json            id -> name pairs from any table whose schema has
                           both an id-like column and a name-like column
    labels.bin             the same pairs in a compact numeric index, so the
                           viewer can load them without parsing 56 MB of JSON

SQLite BLOBs are base64-encoded in JSON. The copy is left as SQLite so any
future tool can read tables the exporter did not anticipate.
"""
import argparse
import base64
import hashlib
import json
import os
import re
import shutil
import sqlite3
import struct
import sys
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[1]
if str(REPO_ROOT) not in sys.path:
    sys.path.insert(0, str(REPO_ROOT))
from tools.re.config import load_game_config  # noqa: E402

_CFG = load_game_config("cgss")
MAGIC = b"SQLite format 3\x00"

DEFAULT_ROOTS = [
    str(_CFG.work_dir / "assets" / "_raw"),
    str(_CFG.work_dir / "device"),
    str(_CFG.work_dir),
]

ID_COLUMN = re.compile(r"(^id$|_id$|^id_)", re.IGNORECASE)
NAME_COLUMN = re.compile(r"^name$|_name$", re.IGNORECASE)


def sqlite_files(roots):
    """Yields paths whose first 16 bytes are the SQLite file signature."""
    seen = set()
    for root in roots:
        root = os.path.abspath(root)
        if not os.path.isdir(root) or root in seen:
            continue
        seen.add(root)

        for directory, _, files in os.walk(root, topdown=True):
            # These trees are tens of gigabytes of unrelated bundles.
            if os.path.basename(directory).lower() in ("cache", "library", "temp"):
                continue

            for name in files:
                path = os.path.join(directory, name)
                try:
                    if os.path.getsize(path) < 100:
                        continue
                    with open(path, "rb") as handle:
                        if handle.read(16) == MAGIC:
                            yield path
                except OSError:
                    continue


def describe(path):
    """Returns (table count, table list) for one SQLite file, or None."""
    try:
        uri = Path(path).as_uri() + "?mode=ro"
        with sqlite3.connect(uri, uri=True) as db:
            tables = [row[0] for row in db.execute(
                "select name from sqlite_master where type='table' "
                "and name not like 'sqlite_%' order by name")]
    except (sqlite3.Error, OSError, ValueError):
        return None
    return len(tables), tables


def json_value(value):
    if isinstance(value, bytes):
        return {"__base64__": base64.b64encode(value).decode("ascii")}
    if isinstance(value, (str, int, float, bool)) or value is None:
        return value
    return str(value)


def safe_name(name):
    """Filesystem-safe but reversible enough for a manifest lookup."""
    return re.sub(r"[^A-Za-z0-9_.-]", "_", name)


def groups_for(table, names):
    """Discovers id/name pairs from one table's column names."""
    groups = []
    names = [n for n in names if n]
    ids = [n for n in names if ID_COLUMN.search(n)]
    label_columns = [n for n in names if NAME_COLUMN.search(n)]
    if not ids or not label_columns:
        return groups

    lowered = table.lower()
    if "chara" in lowered or "idol" in lowered:
        kind = "chara"
    elif "music" in lowered or "song" in lowered:
        kind = "music"
    elif "card" in lowered:
        kind = "card"
    else:
        kind = "other"

    groups.append((table, ids[0], label_columns[0], kind))
    return groups


def schema_groups(db):
    """Builds id/name groups from the database schema alone."""
    groups = []
    tables = [row[0] for row in db.execute(
        "select name from sqlite_master where type='table' "
        "and name not like 'sqlite_%' order by name")]
    for table in tables:
        names = [row[1] for row in db.execute(f'pragma table_info("{table}")')]
        groups.extend(groups_for(table, names))
    return groups


def write_labels(master, out, groups):
    """Writes id/name pairs for every discovered group; returns the count."""
    labels = []
    uri = Path(master).as_uri() + "?mode=ro"
    with sqlite3.connect(uri, uri=True) as db:
        for table, id_column, name_column, kind in groups:
            for key, value in db.execute(
                    f'select "{id_column}", "{name_column}" from "{table}" '
                    f'where "{name_column}" is not null'):
                if key is None or not str(value):
                    continue
                labels.append({"kind": kind, "table": table,
                               "id": str(key), "name": str(value)})

    with open(os.path.join(out, "labels.json"), "w", encoding="utf-8") as handle:
        json.dump(labels, handle, ensure_ascii=False, indent=1)
    return labels


def write_label_index(out, labels):
    """Writes labels.bin: table names + (table, numeric id, name) entries.

    The JSON dump is the readable source of truth; this index exists because a
    desktop viewer should not spend a minute parsing half a million JSON
    objects on every launch. IDs that are not numeric are left in the JSON.
    """
    tables = sorted({entry["table"] for entry in labels})
    table_at = {table: i for i, table in enumerate(tables)}
    entries = []
    for entry in labels:
        try:
            key = int(entry["id"])
        except (TypeError, ValueError):
            continue
        if not -(1 << 63) <= key < (1 << 63):
            continue
        entries.append((table_at[entry["table"]], key,
                        entry["name"].encode("utf-8")))

    path = os.path.join(out, "labels.bin")
    with open(path, "wb") as handle:
        handle.write(b"CGLB")
        handle.write(struct.pack("<I", 1))
        handle.write(struct.pack("<I", len(tables)))
        for table in tables:
            raw = table.encode("utf-8")
            handle.write(struct.pack("<I", len(raw)))
            handle.write(raw)
        handle.write(struct.pack("<I", len(entries)))
        for table, key, raw in entries:
            handle.write(struct.pack("<IqI", table, key, len(raw)))
            handle.write(raw)
    return len(entries)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", default=str(_CFG.data_dir / "master"))
    parser.add_argument("--root", action="append", default=[],
                        help="directory to scan for SQLite files (repeatable)")
    parser.add_argument("--limit", type=int, default=0,
                        help="dump at most N rows per table (0 = all)")
    parser.add_argument("--labels-only", action="store_true",
                        help="regenerate labels.json/labels.bin from <out>/master.sqlite")
    args = parser.parse_args()

    out = os.path.abspath(args.out)
    os.makedirs(out, exist_ok=True)

    if args.labels_only:
        master = os.path.join(out, "master.sqlite")
        if not os.path.exists(master):
            raise SystemExit(f"no master.sqlite in {out}")
        uri = Path(master).as_uri() + "?mode=ro"
        with sqlite3.connect(uri, uri=True) as db:
            groups = schema_groups(db)
        labels = write_labels(master, out, groups)
        indexed = write_label_index(out, labels)
        print(f"[dump] wrote {len(labels)} labels ({indexed} indexed) from {master}", flush=True)
        return

    roots = args.root or DEFAULT_ROOTS
    print("[dump] scanning", len(roots), "roots", flush=True)

    candidates = []
    for path in sqlite_files(roots):
        info = describe(path)
        if info and info[0] > 1:
            candidates.append((info[0], os.path.getsize(path), path))

    if not candidates:
        raise SystemExit("no SQLite database with more than one table found")

    # The master DB is the one with the richest schema; no name is assumed.
    candidates.sort(reverse=True)
    tables_count, size, master = candidates[0]
    print(f"[dump] master: {master} ({size} bytes, {tables_count} tables)", flush=True)
    for count, _, path in candidates[:8]:
        print(f"[dump]   candidate {count:4d} tables {path}", flush=True)

    tables_dir = os.path.join(out, "tables")
    os.makedirs(tables_dir, exist_ok=True)
    shutil.copyfile(master, os.path.join(out, "master.sqlite"))
    digest = hashlib.sha256()
    with open(master, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)

    uri = Path(master).as_uri() + "?mode=ro"
    manifest = {
        "source": master,
        "sha256": digest.hexdigest(),
        "bytes": size,
        "tables": [],
    }
    groups = []
    dumped = 0

    with sqlite3.connect(uri, uri=True) as db:
        names = [row[0] for row in db.execute(
            "select name from sqlite_master where type='table' "
            "and name not like 'sqlite_%' order by name")]

        for table in names:
            cursor = db.execute(f'select * from "{table}"')
            columns = [(d[0], d[1]) for d in cursor.description]
            rows = 0

            path = os.path.join(tables_dir, safe_name(table) + ".json")
            with open(path, "w", encoding="utf-8") as handle:
                handle.write("[")

                for record in cursor:
                    if rows:
                        handle.write(",")
                    obj = {col[0]: json_value(value)
                           for col, value in zip(columns, record)}
                    json.dump(obj, handle, ensure_ascii=False)
                    rows += 1
                    if args.limit and rows >= args.limit:
                        break

                handle.write("]")

            dumped += rows
            manifest["tables"].append({
                "name": table,
                "file": "tables/" + safe_name(table) + ".json",
                "columns": [c[0] for c in columns],
                "types": [c[1] for c in columns],
                "rows": rows,
            })
            groups.extend(groups_for(table, [c[0] for c in columns]))

    with open(os.path.join(out, "master_manifest.json"), "w", encoding="utf-8") as handle:
        json.dump(manifest, handle, ensure_ascii=False, indent=1)

    # One compact lookup file: labels are discovered from the schema, so a new
    # master table with an id/name pair is picked up without code changes.
    labels = write_labels(master, out, groups)
    indexed = write_label_index(out, labels)

    print(f"[dump] wrote {len(manifest['tables'])} tables, {dumped} rows, "
          f"{len(labels)} labels ({indexed} indexed) to {out}", flush=True)


if __name__ == "__main__":
    main()
