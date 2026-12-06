#!/usr/bin/env python3
"""Work out the ETC1 per-pixel index layout from one block and Unity's decode.

For every pixel of a block, find which (subblock, modifier) pair reproduces the
reference colour, then print that grid next to the 32 index bits. The pattern
that appears is the layout the decoder must use.
"""
import struct
import sys

from PIL import Image

from pathlib import Path
HERE = Path(__file__).resolve().parent
REPO_ROOT = HERE.parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(REPO_ROOT))
import proto_retarget as R  # noqa: E402
from etc1 import MODIFIERS  # noqa: E402


def block_payload():
    import json
    from tools.re.config import load_game_config

    cfg = load_game_config("cgss")
    bundles = json.load(open(cfg.data_dir / "bundles.json", encoding="utf-8"))["bundles"]
    h = bundles["3d_tx_body0020_0_0_0.unity3d"]["hash"]
    raw = (cfg.primary_cache_dir / h[:2] / h).read_bytes()
    plain = R.lz4_decompress(raw[16:16 + int.from_bytes(raw[8:12], "little")],
                             int.from_bytes(raw[4:8], "little"))
    fs = R.parse_fs(plain)
    res = [n for n in fs["nodes"] if n[3].endswith(".resS")][0]
    return fs["data"][res[0]:res[0] + res[1]]


def endpoints(block1):
    diff = (block1 >> 1) & 1
    if diff:
        r1 = (block1 >> 27) & 0x1F
        g1 = (block1 >> 19) & 0x1F
        b1 = (block1 >> 11) & 0x1F

        def s3(v):
            return v - 8 if v & 4 else v

        r2 = max(0, min(31, r1 + s3((block1 >> 24) & 7)))
        g2 = max(0, min(31, g1 + s3((block1 >> 16) & 7)))
        b2 = max(0, min(31, b1 + s3((block1 >> 8) & 7)))
        c1 = ((r1 << 3) | (r1 >> 2), (g1 << 3) | (g1 >> 2), (b1 << 3) | (b1 >> 2))
        c2 = ((r2 << 3) | (r2 >> 2), (g2 << 3) | (g2 >> 2), (b2 << 3) | (b2 >> 2))
    else:
        c1 = [((block1 >> s) & 0xF) * 17 for s in (28, 20, 12)]
        c2 = [((block1 >> s) & 0xF) * 17 for s in (24, 16, 8)]
        c1, c2 = tuple(c1), tuple(c2)
    return c1, c2, (block1 >> 5) & 7, (block1 >> 2) & 7, (block1 >> 1) & 1, block1 & 1


def main():
    data = block_payload()
    from tools.re.config import load_game_config
    cfg = load_game_config("cgss")
    ref = Image.open(cfg.root_dir / "viewer" / "preview" / "rt_tex_retargeted.png").convert("RGBA")
    width, height = ref.size
    px = ref.load()

    for bx, by in [(0, 0), (5, 3), (40, 60)]:
        offset = (by * (width // 4) + bx) * 8
        block1, block2 = struct.unpack_from(">II", data, offset)
        c1, c2, t1, t2, diff, flip = endpoints(block1)
        print(f"\nblock ({bx},{by}) diff={diff} flip={flip} tables={t1},{t2}")
        print("  c1", c1, "c2", c2)
        print("  block2 bits", format(block2, "032b"))

        grid = []
        for y in range(4):
            row = []
            for x in range(4):
                sx, sy = bx * 4 + x, by * 4 + y
                r, g, b, _ = px[sx, height - 1 - sy]
                best = None
                for sub, (base, table) in enumerate(((c1, t1), (c2, t2))):
                    for idx, d in enumerate(MODIFIERS[table]):
                        col = tuple(max(0, min(255, v + d)) for v in base)
                        if col == (r, g, b):
                            best = (sub, idx)
                row.append(f"{best[0]}{best[1]}" if best else "??")
            grid.append(row)

        print("  (subblock, modifier) per pixel, top row first:")
        for row in grid:
            print("    " + " ".join(f"{c:>2}" for c in row))
        print("  index bits per pixel, MSB-first row-major:")
        for y in range(4):
            print("    " + " ".join(
                f"{(block2 >> (2 * (15 - (4 * y + x)))) & 3:>2}" for x in range(4)))


if __name__ == "__main__":
    main()
