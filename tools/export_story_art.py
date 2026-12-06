#!/usr/bin/env python3
"""export_story_art.py — index the story art already in the downloaded cache.

    python -I tools/export_story_art.py
    python -I tools/export_story_art.py --limit 500 --jobs 8
    python -I tools/export_story_art.py --no-scan

Writes viewer/Data/master/story_art.json, the fast path StoryVisuals reads:

    stories         1000001 -> {"title": "story_title_1000001.unity3d",
                                "thumbnail": "story_thumbnail_1000001.unity3d"}
    background_ids  3011 -> "bg_c3011.unity3d"
    backgrounds     "事務所" -> "bg_c3011.unity3d"

There is no master table that maps a scene label to a background. Every table
was checked: the only ones that mention 事務所 are location lists
(`card_location`, `sector3d_location`, `text_data` category 1) and none of them
carries a background id, while the tables that do carry one
(`story_leadercommu_data`, `live_data`, ...) key it by character or song.

The background a story actually shows is command 7, and its argument is a bg
id: `3011` -> `bg_c3011.unity3d`, a six-digit card id -> `card_bg_<id>.unity3d`
(the card illustration a 特訓 episode opens on). `background_ids` is read
straight off those bundle names, so it is complete without opening a script.

Command 36 is the caption the reader prints over the art (事務所, 数日後,
LIVE後). `backgrounds` is derived from the scripts: every command 36 label is
paired with the command 7 in force when it appears. Labels seen over more than
one background (LIVE後 has twelve) are left out rather than guessed; the viewer
uses the exact command 7 id and only consults this map when a script has none.

The master database is found by its SQLite signature, not by filename, and the
mapping search is driven by the schema, so a future table that does pair a
label with an id is picked up without editing this file.
"""
import argparse
import base64
import json
import os
import re
import sqlite3
import struct
import sys
import time
from concurrent.futures import ProcessPoolExecutor

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if REPO_ROOT not in sys.path:
    sys.path.insert(0, REPO_ROOT)
from tools.re.config import load_game_config  # noqa: E402

ROOT = str(load_game_config("cgss").root_dir)
MAGIC = b"SQLite format 3\x00"
ID_COLUMN = re.compile(r"(^id$|_id$|^id_|(^|_)bg($|_))", re.IGNORECASE)
NAME_COLUMN = re.compile(r"name$|^name$|text$|title$|label$|discription$", re.IGNORECASE)

# A label map found in master data has to be a real table, not a numeric
# coincidence between a three-row reward table and the bg id range.
MIN_MAPPING_ROWS = 5
MIN_MAPPING_RATIO = 0.8


# --------------------------------------------------------------------- index

def read_index(path):
    """bundles.bin (CGBI) or bundles.json -> {name: (hash, present)}."""
    with open(path, "rb") as handle:
        head = handle.read(8)
    if head[:4] == b"CGBI":
        with open(path, "rb") as handle:
            data = handle.read()
        at = 6
        count = struct.unpack_from("<I", data, at)[0]
        at += 4
        out = {}
        for _ in range(count):
            length = struct.unpack_from("<H", data, at)[0]
            at += 2
            name = data[at:at + length].decode("utf-8")
            at += length
            length = struct.unpack_from("<H", data, at)[0]
            at += 2
            digest = data[at:at + length].decode("ascii")
            at += length
            at += 8  # size
            present = data[at] != 0
            at += 1
            out[name] = (digest, present)
        return out

    with open(path, "rb") as handle:
        doc = json.load(handle)
    return {name: (info["hash"], info["present"]) for name, info in doc["bundles"].items()}


def ids_of(index, prefix, suffix=".unity3d"):
    """Story/bg bundle names -> {numeric id: name}, present bundles only."""
    out = {}
    for name, (_, present) in index.items():
        if not present or not name.startswith(prefix) or not name.endswith(suffix):
            continue
        tail = name[len(prefix):-len(suffix)]
        if tail.isdigit() and int(tail) > 0:  # 0000000 is the game's placeholder
            out[int(tail)] = name
    return out


# -------------------------------------------------------------------- master

def sqlite_files(roots):
    """Yields paths whose first 16 bytes are the SQLite file signature."""
    seen = set()
    for root in roots:
        root = os.path.abspath(root)
        if not os.path.isdir(root) or root in seen:
            continue
        seen.add(root)

        for directory, _, files in os.walk(root, topdown=True):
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


def is_sqlite(path):
    try:
        with open(path, "rb") as handle:
            return handle.read(16) == MAGIC
    except OSError:
        return False


def find_master(explicit, roots):
    """The SQLite file with the most tables; None when none is found."""
    if explicit:
        return explicit if os.path.isfile(explicit) else None

    # The dump keeps its copy beside the manifest; validating the signature
    # keeps a renamed or truncated file from being trusted.
    for candidate in (os.path.join(roots[0], "master.sqlite"),):
        if os.path.isfile(candidate) and is_sqlite(candidate):
            return candidate

    best, best_count = None, -1
    for path in sqlite_files(roots):
        try:
            uri = "file:" + path.replace("\\", "/") + "?mode=ro"
            with sqlite3.connect(uri, uri=True) as db:
                count = db.execute(
                    "select count(*) from sqlite_master where type='table'").fetchone()[0]
        except (sqlite3.Error, OSError, ValueError):
            continue
        if count > best_count:
            best, best_count = path, count
    return best


def probe_master(path, bg_ids):
    """Looks for a table that pairs a text label with a background id.

    Schema-driven: every table and every column is considered. A column is a
    candidate when most of its values are known bg ids; the table is a mapping
    when it also has a text column holding Japanese scene names.

    Returns (mapping, notes): mapping is {label: bg id} or {}, notes are the
    lines the report prints about what was and was not found.
    """
    notes = []
    if not path:
        notes.append("no master database found; skipping the mapping search")
        return {}, notes

    uri = "file:" + path.replace("\\", "/") + "?mode=ro"
    with sqlite3.connect(uri, uri=True) as db:
        tables = [row[0] for row in db.execute(
            "select name from sqlite_master where type='table' "
            "and name not like 'sqlite_%' order by name")]

        bg_columns = []
        for table in tables:
            columns = [(row[1], row[2]) for row in db.execute(f'pragma table_info("{table}")')]
            for column, kind in columns:
                if kind != "INTEGER" or not ID_COLUMN.search(column):
                    continue
                try:
                    values = [row[0] for row in db.execute(
                        f'select distinct "{column}" from "{table}" '
                        f'where "{column}" is not null limit 5000')]
                except sqlite3.Error:
                    continue
                values = [value for value in values if isinstance(value, int)]
                if len(values) < MIN_MAPPING_ROWS:
                    continue
                overlap = sum(1 for value in values if value in bg_ids)
                if overlap >= MIN_MAPPING_ROWS and overlap >= MIN_MAPPING_RATIO * len(values):
                    bg_columns.append((table, column, len(values), overlap))

        if not bg_columns:
            notes.append(f"{len(tables)} master tables: none has a column of background ids")
            return {}, notes

        notes.append(f"{len(tables)} master tables; background-id columns: " +
                     ", ".join(f"{table}.{column}" for table, column, _, _ in bg_columns))

        mapping = {}
        for table, id_column, _, _ in bg_columns:
            columns = [(row[1], row[2]) for row in db.execute(f'pragma table_info("{table}")')]
            for column, kind in columns:
                if kind != "TEXT" or not NAME_COLUMN.search(column):
                    continue
                try:
                    rows = db.execute(
                        f'select "{id_column}", "{column}" from "{table}" '
                        f'where "{column}" is not null').fetchall()
                except sqlite3.Error:
                    continue
                pairs = [(str(key), label) for key, label in rows
                         if isinstance(label, str) and not label.isdigit()]
                if len(pairs) < MIN_MAPPING_ROWS:
                    continue
                if not any(ord(ch) > 0x2E80 for _, label in pairs for ch in label):
                    continue
                for key, label in pairs:
                    mapping.setdefault(label, key)
                notes.append(f"candidate label map {table}.{column} -> "
                             f"{table}.{id_column} ({len(pairs)} rows)")

        if not mapping:
            notes.append("no background-id column has a text label beside it; "
                         "labels are derived from the story scripts")
        else:
            notes.append("candidate labels are used only for captions the "
                         "scripts also contain; story labels come from the scripts")
        return mapping, notes


# -------------------------------------------------------------------- scripts

_WORKER = {}


def _init_worker(cache):
    _WORKER["cache"] = cache


def _decode_arg(payload):
    raw = bytearray(payload)
    for i in range(0, len(raw), 3):
        raw[i] ^= 0xFF
    try:
        return base64.b64decode(bytes(raw)).decode("utf-8")
    except (ValueError, UnicodeDecodeError):
        return None


def _read_rows(data):
    """(command, first argument) for every row; other arguments are skipped."""
    rows = []
    at = 0
    size = len(data)
    while at + 2 <= size:
        command = struct.unpack_from(">H", data, at)[0]
        at += 2
        first = None
        index = 0
        while at + 4 <= size:
            length = struct.unpack_from(">I", data, at)[0]
            at += 4
            if length == 0:
                break
            if length > size - at:
                return rows
            if index == 0 and command in (7, 36):
                first = _decode_arg(data[at:at + length])
            at += length
            index += 1
        rows.append((command, first))
    return rows


def _story_bytes(digest):
    path = os.path.join(_WORKER["cache"], digest[:2], digest)
    with open(path, "rb") as handle:
        raw = handle.read()
    if len(raw) >= 16 and struct.unpack_from("<I", raw, 0)[0] == 100:
        raw_size, packed, method = struct.unpack_from("<III", raw, 4)
        if method == 1:
            import lz4.block
            raw = lz4.block.decompress(raw[16:16 + packed], uncompressed_size=raw_size)

    import UnityPy
    env = UnityPy.load(raw)
    for obj in env.objects:
        if obj.type.name == "TextAsset":
            script = obj.read().m_Script
            return script.encode("utf-8", "surrogateescape") if isinstance(script, str) else bytes(script)
    return None


def _scan(task):
    """One story -> (name, [(label, bg id)], error)."""
    name, digest = task
    try:
        data = _story_bytes(digest)
    except Exception as error:  # a broken bundle must not stop the scan
        return name, [], f"{type(error).__name__}: {error}"
    if data is None:
        return name, [], "no TextAsset"

    pairs = []
    current = None
    for command, value in _read_rows(data):
        if not value:
            continue
        if command == 7:
            current = value
        elif command == 36 and current:
            pairs.append((value, current))
    return name, pairs, None


def scan_scripts(tasks, cache, jobs):
    """Runs _scan over every story, in parallel when possible."""
    _WORKER["cache"] = cache

    if jobs > 1 and len(tasks) > 32:
        try:
            with ProcessPoolExecutor(max_workers=jobs, initializer=_init_worker,
                                     initargs=(cache,)) as pool:
                for result in pool.map(_scan, tasks, chunksize=16):
                    yield result
            return
        except (OSError, RuntimeError) as error:
            print(f"[story-art] parallel scan failed ({error}); continuing in one process")

    for task in tasks:
        yield _scan(task)


# --------------------------------------------------------------------- export

def build(root, limit, jobs, no_scan):
    data_dir = os.path.join(root, "viewer", "Data")
    index_path = os.path.join(data_dir, "bundles.bin")
    if not os.path.isfile(index_path):
        index_path = os.path.join(data_dir, "bundles.json")
    cache = os.path.join(root, "cache")

    print(f"[story-art] index {index_path}")
    index = read_index(index_path)
    print(f"[story-art] {len(index):,} bundles")

    titles = ids_of(index, "story_title_")
    thumbnails = ids_of(index, "story_thumbnail_")
    scripts = ids_of(index, "story_storydata_")
    bg_bundles = ids_of(index, "bg_c")
    card_bundles = ids_of(index, "card_bg_")

    stories = {}
    for story_id in sorted(set(titles) | set(thumbnails)):
        entry = {}
        if story_id in titles:
            entry["title"] = titles[story_id]
        if story_id in thumbnails:
            entry["thumbnail"] = thumbnails[story_id]
        stories[str(story_id)] = entry
    print(f"[story-art] {len(titles):,} titles, {len(thumbnails):,} thumbnails, "
          f"{len(stories):,} stories")

    background_ids = {str(key): name for key, name in sorted(bg_bundles.items())}
    print(f"[story-art] {len(background_ids):,} bg_c backgrounds, "
          f"{len(card_bundles):,} card backgrounds")

    master = find_master(None, [
        os.path.join(root, "viewer", "Data", "master"),
        os.path.join(root, "work"),
    ])
    if master and os.path.basename(master) == "master.sqlite":
        print(f"[story-art] master {master}")
    labels, notes = probe_master(master, set(bg_bundles))
    for note in notes:
        print("[story-art] " + note)

    # Scripts are the only place the scene label and its background meet.
    scanned = 0
    failed = 0
    seen = {}
    tasks = [(name, index[name][0]) for name in sorted(scripts.values())]
    if limit:
        tasks = tasks[:limit]
    if not no_scan and tasks:
        started = time.time()
        for name, pairs, error in scan_scripts(tasks, cache, jobs):
            scanned += 1
            if error:
                failed += 1
                if failed <= 5:
                    print(f"[story-art] {name}: {error}")
                continue
            for label, bg_id in pairs:
                seen.setdefault(label, {}).setdefault(bg_id, 0)
                seen[label][bg_id] += 1
        elapsed = time.time() - started
        print(f"[story-art] scanned {scanned:,} scripts in {elapsed:.1f}s "
              f"({elapsed / max(scanned, 1) * 1000:.0f} ms each, {jobs} job(s))")
        if failed:
            print(f"[story-art] {failed:,} scripts could not be read")

    def bundle_for(bg_id):
        """bg_c first; a six-digit card id only has a card_bg_<id> bundle."""
        if not bg_id.isdigit():
            return None
        return bg_bundles.get(int(bg_id)) or card_bundles.get(int(bg_id))

    backgrounds = {}
    ambiguous = 0
    unresolved = []
    for label, counts in sorted(seen.items()):
        if len(counts) > 1:
            ambiguous += 1
            continue
        bg_id = next(iter(counts))
        name = bundle_for(bg_id)
        if name is None:
            unresolved.append(f"{label} ({bg_id})")
            continue
        backgrounds[label] = name

    # A master label only fills in a caption the scripts actually use, and only
    # when the scripts left it ambiguous. Master tables that pair a label with a
    # bg id today describe meetup scenarios, not story captions, so this adds
    # nothing a story does not already know.
    filled = 0
    for label, bg_id in labels.items():
        if label not in seen or label in backgrounds:
            continue
        name = bundle_for(bg_id)
        if name is not None:
            backgrounds[label] = name
            filled += 1

    print(f"[story-art] {len(backgrounds):,} labels mapped, {ambiguous:,} ambiguous "
          f"(left out), {len(unresolved):,} with no bundle, {filled:,} from master data")
    if unresolved:
        print("[story-art] unresolved: " + ", ".join(unresolved[:8]))

    return {
        "version": 1,
        "generated": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "source": {
            "index": index_path.replace("\\", "/"),
            "master": master.replace("\\", "/") if master else None,
            "scripts_scanned": scanned,
            "scripts_available": len(scripts),
            "master_notes": notes,
        },
        "notes": [
            "Command 36 is a scene caption, not a background key; command 7 "
            "carries the background id.",
            "backgrounds holds only labels whose every scanned occurrence names "
            "one background; ambiguous labels are resolved from command 7.",
            "background_ids is bg_c bundles; a six-digit command 7 id resolves to "
            "card_bg_<id>.unity3d instead.",
        ],
        "stories": stories,
        "background_ids": background_ids,
        "backgrounds": backgrounds,
    }


def main():
    parser = argparse.ArgumentParser(description="index story title, thumbnail and background bundles")
    parser.add_argument("--root", default=ROOT, help="viewer root (default %(default)s)")
    parser.add_argument("--out", help="output path (default <root>/viewer/Data/master/story_art.json)")
    parser.add_argument("--limit", type=int, default=0, help="scan at most N scripts (0 = all)")
    parser.add_argument("--jobs", type=int, default=min(8, os.cpu_count() or 1),
                        help="script scan processes (default %(default)s)")
    parser.add_argument("--no-scan", action="store_true", help="skip the script scan")
    parser.add_argument("--samples", type=int, default=3, help="label mappings to print")
    args = parser.parse_args()

    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    root = args.root.replace("\\", "/").rstrip("/")
    out = args.out or os.path.join(root, "viewer", "Data", "master", "story_art.json")

    art = build(root, args.limit, args.jobs, args.no_scan)

    os.makedirs(os.path.dirname(out), exist_ok=True)
    with open(out, "w", encoding="utf-8", newline="\n") as handle:
        json.dump(art, handle, ensure_ascii=False, indent=1, sort_keys=True)
        handle.write("\n")

    size = os.path.getsize(out)
    print(f"[story-art] wrote {out} ({size / 1024:.0f} KiB)")
    print(f"[story-art] {len(art['stories']):,} stories, "
          f"{len(art['background_ids']):,} background ids, "
          f"{len(art['backgrounds']):,} labels")

    for label, name in list(art["backgrounds"].items())[:args.samples]:
        print(f"[story-art] sample {label} -> {name}")


if __name__ == "__main__":
    main()
