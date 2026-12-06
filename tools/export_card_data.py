#!/usr/bin/env python3
"""export_card_data.py — the card catalogue the Unity card gallery reads.

The aggregated master DB has no manifest row and no stable filename, so it is
found the same way dump_master.py finds it: scan for the SQLite signature and
keep the richest schema. The table and column names are read from that schema
as well; a master that renames `hp_max` to `hp` still exports, a missing column
becomes 0/"" rather than an error, and `card_data`/`chara_data` are only
preferred names, not requirements.

    python -I tools/export_card_data.py [--db FILE] [--out FILE]
                                        [--root DIR ...] [--min-rows N]

Output (default viewer/Data/master/cards.json) is one compact JSON array,
sorted by card id:

    {id, name, chara_id, chara_name, rarity, attribute,
     hp, vocal, dance, visual, skill_id, open_story_id, solo_live, voice_flag}

A binary twin is not written: 4,314 records are under a megabyte of compact
JSON, and the viewer parses them in one JsonUtility call, so a second format
would only add a way for the two files to disagree.
"""
import argparse
import json
import os
import sqlite3
import sys
from contextlib import closing
from pathlib import Path

MAGIC = b"SQLite format 3\x00"

REPO = Path(__file__).resolve().parent.parent
DEFAULT_OUT = REPO / "viewer" / "Data" / "master" / "cards.json"
DEFAULT_ROOTS = [REPO / "work" / "assets" / "_raw"]

# Output key -> column names to try, in order. A master that spells a stat
# `hp` instead of `hp_max` is handled without a code change; a master that has
# neither exports 0 for it.
CARD_COLUMNS = {
    "id": ("id", "card_id"),
    "name": ("name", "card_name"),
    "chara_id": ("chara_id", "character_id"),
    "rarity": ("rarity",),
    "attribute": ("attribute",),
    "hp": ("hp_max", "hp"),
    "vocal": ("vocal_max", "vocal"),
    "dance": ("dance_max", "dance"),
    "visual": ("visual_max", "visual"),
    "skill_id": ("skill_id",),
    "open_story_id": ("open_story_id",),
    "solo_live": ("solo_live",),
    "voice_flag": ("voice_flag",),
}

CARD_ORDER = ("id", "name", "chara_id", "chara_name", "rarity", "attribute",
              "hp", "vocal", "dance", "visual", "skill_id", "open_story_id",
              "solo_live", "voice_flag")

# `card_data` and `chara_data` are the names this master happens to use; the
# fallbacks let a renamed table still be found from its columns alone.
CARD_TABLE_HINTS = ("card_data",)
CHAR_TABLE_HINTS = ("chara_data", "character_data", "idol_data")


def sqlite_files(roots):
    """Yields files whose first 16 bytes are the SQLite signature."""
    seen = set()
    for root in roots:
        root = os.path.abspath(str(root))
        if not os.path.isdir(root) or root in seen:
            continue
        seen.add(root)

        for directory, dirnames, filenames in os.walk(root, topdown=True):
            # Asset caches under these names are tens of gigabytes of bundles.
            dirnames[:] = [d for d in dirnames
                           if d.lower() not in ("cache", "library", "temp")]
            for name in filenames:
                path = os.path.join(directory, name)
                try:
                    if os.path.getsize(path) < 100:
                        continue
                    with open(path, "rb") as handle:
                        if handle.read(16) == MAGIC:
                            yield path
                except OSError:
                    continue


def table_names(db):
    return [row[0] for row in db.execute(
        "select name from sqlite_master where type='table' "
        "and name not like 'sqlite_%' order by name")]


def columns_of(db, table):
    return [row[1] for row in db.execute(f'pragma table_info("{table}")')]


def find_card_table(db, tables):
    """The table holding card rows, by name first and schema second."""
    by_lower = {name.lower(): name for name in tables}
    for hint in CARD_TABLE_HINTS:
        if hint in by_lower:
            return by_lower[hint]

    # A card table has to identify itself: an id, a name, a character and a
    # rarity, under whichever spellings CARD_COLUMNS accepts.
    required = ("id", "name", "chara_id", "rarity")
    for table in tables:
        columns = columns_of(db, table)
        if all(pick_column(columns, CARD_COLUMNS[key]) for key in required):
            return table
    return None


def find_chara_table(db, tables, card_table):
    """The table mapping chara ids to names, never the card table itself."""
    by_lower = {name.lower(): name for name in tables}
    for hint in CHAR_TABLE_HINTS:
        if hint in by_lower and by_lower[hint] != card_table:
            return by_lower[hint]

    best = None
    for table in tables:
        if table == card_table:
            continue
        columns = columns_of(db, table)
        if not pick_column(columns, ("chara_id", "character_id", "id")):
            continue
        if not pick_column(columns, ("name",)):
            continue
        # Prefer the obvious character table, then the smallest one.
        score = ("chara" in table.lower() or "idol" in table.lower(),
                 -len(columns))
        if best is None or score > best[0]:
            best = (score, table)
    return best[1] if best else None


def pick_column(columns, candidates):
    by_lower = {name.lower(): name for name in columns}
    for candidate in candidates:
        if candidate in by_lower:
            return by_lower[candidate]
    return None


def as_int(value, default=0):
    if value is None:
        return default
    if isinstance(value, bool):
        return int(value)
    if isinstance(value, int):
        return value
    if isinstance(value, float):
        return int(value)
    try:
        return int(str(value).strip())
    except (TypeError, ValueError):
        return default


def as_text(value):
    return "" if value is None else str(value)


def read_cards(db, table):
    """Reads one row per card using whichever of the expected columns exist."""
    columns = columns_of(db, table)
    mapping = {key: pick_column(columns, names)
               for key, names in CARD_COLUMNS.items()}
    if mapping["id"] is None:
        raise SystemExit(f'"{table}" has no id-like column; cannot export cards')

    select = ", ".join(f'"{mapping[key]}"' if mapping[key] else "NULL"
                       for key in CARD_COLUMNS)
    rows = []
    for record in db.execute(f'select {select} from "{table}"'):
        row = {}
        for key, value in zip(CARD_COLUMNS, record):
            row[key] = as_text(value) if key == "name" else as_int(value)
        rows.append(row)

    # A master may carry the same card twice (evolution rows); the last one
    # wins, exactly as a dictionary-backed loader would see it.
    by_id = {}
    for row in rows:
        by_id[row["id"]] = row
    missing = [key for key, column in mapping.items() if column is None]
    return [by_id[key] for key in sorted(by_id)], mapping, missing


def read_chara_names(db, table):
    if not table:
        return {}
    columns = columns_of(db, table)
    id_column = pick_column(columns, ("chara_id", "character_id", "id"))
    name_column = pick_column(columns, ("name",))
    if not id_column or not name_column:
        return {}

    names = {}
    for key, value in db.execute(
            f'select "{id_column}", "{name_column}" from "{table}"'):
        chara_id = as_int(key, None)
        name = as_text(value).strip()
        if chara_id is None or not name or chara_id in names:
            continue
        names[chara_id] = name
    return names


def describe(path):
    """Returns (tables, card table) for one SQLite file, or None."""
    try:
        uri = Path(path).as_uri() + "?mode=ro"
        with closing(sqlite3.connect(uri, uri=True)) as db:
            tables = table_names(db)
            return tables, find_card_table(db, tables)
    except (sqlite3.Error, OSError, ValueError):
        return None


def find_master(roots):
    """Picks the SQLite file with a card table, breaking ties by schema size."""
    candidates = []
    for path in sqlite_files(roots):
        info = describe(path)
        if not info:
            continue
        tables, card_table = info
        if not tables:
            continue
        candidates.append((card_table is not None, len(tables),
                           os.path.getsize(path), path, card_table))

    if not candidates:
        raise SystemExit("no SQLite database found under " +
                         ", ".join(str(root) for root in roots) +
                         " (pass --db)")

    candidates.sort(key=lambda item: item[:3], reverse=True)
    has_cards, _, size, path, card_table = candidates[0]
    if not has_cards:
        raise SystemExit(f"{path} is the richest database but has no card table; "
                         "pass --db with the master database")
    return path, size, card_table, candidates


def main():
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except (AttributeError, OSError):
        pass

    parser = argparse.ArgumentParser()
    parser.add_argument("--db", help="master SQLite file (skips discovery)")
    parser.add_argument("--out", default=str(DEFAULT_OUT),
                        help="cards.json path (default: %(default)s)")
    parser.add_argument("--root", action="append", default=[],
                        help="directory to scan for SQLite files (repeatable)")
    parser.add_argument("--min-rows", type=int, default=4000,
                        help="fail when fewer cards than this are exported")
    args = parser.parse_args()

    roots = args.root or [str(root) for root in DEFAULT_ROOTS]

    if args.db:
        db_path = os.path.abspath(args.db)
        if not os.path.exists(db_path):
            raise SystemExit(f"no such database: {db_path}")
        size = os.path.getsize(db_path)
        uri = Path(db_path).as_uri() + "?mode=ro"
        with closing(sqlite3.connect(uri, uri=True)) as db:
            tables = table_names(db)
            card_table = find_card_table(db, tables)
        if not card_table:
            raise SystemExit(f"{db_path} has no table that looks like cards")
        candidates = []
    else:
        db_path, size, card_table, candidates = find_master(roots)

    print(f"[cards] db: {db_path} ({size:,} bytes)", flush=True)
    for has_cards, table_count, cand_size, path, _ in candidates[:5]:
        print(f"[cards]   candidate {table_count:4d} tables "
              f"{'card' if has_cards else '    '} {path}", flush=True)

    uri = Path(db_path).as_uri() + "?mode=ro"
    with closing(sqlite3.connect(uri, uri=True)) as db:
        tables = table_names(db)
        card_table = find_card_table(db, tables)
        if not card_table:
            raise SystemExit(f"{db_path} has no table that looks like cards")
        chara_table = find_chara_table(db, tables, card_table)

        rows, mapping, missing = read_cards(db, card_table)
        chara_names = read_chara_names(db, chara_table)

    if len(rows) < args.min_rows:
        raise SystemExit(f"only {len(rows)} cards in {card_table}; "
                         f"expected at least {args.min_rows}")

    ids = {row["id"] for row in rows}
    if len(ids) != len(rows):
        raise SystemExit(f"{card_table} has duplicate card ids after dedupe")

    cards = []
    joined = 0
    for row in rows:
        chara_name = chara_names.get(row["chara_id"], "")
        if chara_name:
            joined += 1
        card = {"id": row["id"], "name": row["name"],
                "chara_id": row["chara_id"], "chara_name": chara_name}
        for key in CARD_ORDER:
            if key not in card:
                card[key] = row[key]
        cards.append({key: card[key] for key in CARD_ORDER})

    out_path = os.path.abspath(args.out)
    os.makedirs(os.path.dirname(out_path), exist_ok=True)
    text = json.dumps(cards, ensure_ascii=False, separators=(",", ":"))
    with open(out_path, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(text)
        handle.write("\n")

    # Read the result back: a truncated or mis-encoded file must fail here,
    # not in the viewer.
    with open(out_path, encoding="utf-8") as handle:
        check = json.load(handle)
    if len(check) != len(cards):
        raise SystemExit(f"{out_path}: wrote {len(cards)} cards but read {len(check)}")

    print(f"[cards] {card_table}: {len(rows):,} cards, "
          f"columns {len(mapping) - len(missing)}/{len(mapping)} mapped", flush=True)
    if missing:
        print("[cards] missing columns (exported as 0/\"\"): " +
              ", ".join(missing), flush=True)
    print(f"[cards] {chara_table or '(no chara table)'}: "
          f"{len(chara_names):,} names, joined {joined:,}/{len(rows):,}", flush=True)
    print(f"[cards] wrote {len(cards):,} cards to {out_path} "
          f"({os.path.getsize(out_path):,} bytes)", flush=True)

    for card in cards[:3] + cards[-1:]:
        print("[cards] sample " + json.dumps(card, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    main()
