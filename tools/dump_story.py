#!/usr/bin/env python3
"""dump_story.py — decode CGSS story TextAssets offline.

    python -I tools/dump_story.py --file work/export/text/storydata_4000001
    python -I tools/dump_story.py --bundle story_storydata_1000001.unity3d
    python -I tools/dump_story.py --bundle story_storydata_1000001.unity3d --rows

The format is big-endian command rows with Base64 UTF-8 arguments inverted at
every third byte; see docs/decode-playbook.md section 4.13.
"""
import argparse
import base64
import os
import struct
import sys

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
if REPO_ROOT not in sys.path:
    sys.path.insert(0, REPO_ROOT)
from tools.re.config import load_game_config  # noqa: E402

_CFG = load_game_config("cgss")
INDEX = str(_CFG.data_dir / "bundles.bin")
CACHE = str(_CFG.primary_cache_dir)


def decode_arg(payload):
    raw = bytearray(payload)
    for i in range(0, len(raw), 3):
        raw[i] ^= 0xFF
    text = base64.b64decode(bytes(raw)).decode("utf-8")
    return text.replace("\\n", "\n")


def parse(data):
    """Returns (rows, consumed). One row is (command, [args])."""
    rows = []
    at = 0
    while at + 2 <= len(data):
        command = struct.unpack_from(">H", data, at)[0]
        at += 2
        args = []
        while True:
            if at + 4 > len(data):
                raise ValueError("row has no terminator")
            length = struct.unpack_from(">I", data, at)[0]
            at += 4
            if length == 0:
                break
            if length > len(data) - at:
                raise ValueError("argument runs past end")
            args.append(decode_arg(data[at:at + length]))
            at += length
        rows.append((command, args))
    return rows, at


def prose(text, minimum):
    if len(text) < minimum or "/" in text or "\\" in text or text.isdigit():
        return False
    if all(ch.isdigit() or ch in ":,. -" for ch in text):
        return False
    token = "_" in text and all(ord(c) < 128 and (c.isalnum() or c in "_-") for c in text)
    return not token


def bundle_text(name, index_path, cache):
    """Name -> TextAsset bytes, straight from the content-addressed cache."""
    data = open(index_path, "rb").read()
    at = 4
    _, count = struct.unpack_from("<HI", data, at)
    at += 6
    for _ in range(count):
        name_length = struct.unpack_from("<H", data, at)[0]
        at += 2
        candidate = data[at:at + name_length].decode("utf-8")
        at += name_length
        hash_length = struct.unpack_from("<H", data, at)[0]
        at += 2
        digest = data[at:at + hash_length].decode("ascii")
        at += hash_length
        at += 8  # size
        present = data[at]
        at += 1
        if candidate != name:
            continue
        if not present:
            raise SystemExit(name + " is in the index but not on disk")
        path = os.path.join(cache, digest[:2], digest)
        raw = open(path, "rb").read()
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
        raise SystemExit(name + " has no TextAsset")
    raise SystemExit(name + " is not in " + index_path)


def main():
    parser = argparse.ArgumentParser()
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--file", help="extracted TextAsset file")
    source.add_argument("--bundle", help="bundle name in viewer/Data/bundles.bin")
    parser.add_argument("--rows", action="store_true", help="include command ids and arguments")
    parser.add_argument("--index", default=INDEX)
    parser.add_argument("--cache", default=CACHE)
    args = parser.parse_args()

    sys.stdout.reconfigure(encoding="utf-8")
    data = open(args.file, "rb").read() if args.file else bundle_text(args.bundle, args.index, args.cache)
    rows, used = parse(data)
    print("[story] %d bytes, %d consumed, %d rows" % (len(data), used, len(rows)))

    count = 0
    for command, values in rows:
        if args.rows:
            print("%4d %s" % (command, values))
        elif len(values) >= 2 and prose(values[1], 2):
            print("%s: %s" % (values[0], values[1]))
            count += 1
        elif len(values) == 1 and prose(values[0], 4):
            print(values[0])
            count += 1
    if not args.rows:
        print("[story] %d dialogue lines" % count)


if __name__ == "__main__":
    main()
