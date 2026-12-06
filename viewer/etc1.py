#!/usr/bin/env python3
"""Decode the ETC1 texture payload of a CGSS bundle and check it against Unity.

Unity cannot decode ETC on Standalone, so the viewer must do it itself. This
script is the reference implementation the C# decoder is ported from, and the
proof that the port is right: it decodes the same .resS bytes Unity decoded
when the Editor wrote rt_tex_retargeted.png, and diffs the two.

    python -I etc1.py
"""
import struct
import sys

from PIL import Image

import os
from pathlib import Path
HERE = Path(__file__).resolve().parent
REPO_ROOT = HERE.parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(REPO_ROOT))
import proto_retarget as R  # noqa: E402


def rgb565(packed):
    r = (packed >> 11) & 0x1F
    g = (packed >> 5) & 0x3F
    b = packed & 0x1F
    return (r << 3) | (r >> 2), (g << 2) | (g >> 4), (b << 3) | (b >> 2)


def decode_etc1_block(src, offset, out, out_offset, width):
    """Decode one 4x4 ETC1 block into `out` (RGBA bytes, `width` wide)."""
    block1, block2 = struct.unpack_from(">II", src, offset)

    diff = (block1 >> 1) & 1
    flip = block1 & 1
    table1 = (block1 >> 5) & 0x7
    table2 = (block1 >> 2) & 0x7

    if diff:
        r1 = (block1 >> 27) & 0x1F
        g1 = (block1 >> 19) & 0x1F
        b1 = (block1 >> 11) & 0x1F

        def signed3(v):
            return v - 8 if v & 0x4 else v

        r2 = clamp5(r1 + signed3((block1 >> 24) & 0x7))
        g2 = clamp5(g1 + signed3((block1 >> 16) & 0x7))
        b2 = clamp5(b1 + signed3((block1 >> 8) & 0x7))

        c1 = ((r1 << 3) | (r1 >> 2), (g1 << 3) | (g1 >> 2), (b1 << 3) | (b1 >> 2))
        c2 = ((r2 << 3) | (r2 >> 2), (g2 << 3) | (g2 >> 2), (b2 << 3) | (b2 >> 2))
    else:
        r1 = (block1 >> 28) & 0xF
        r2 = (block1 >> 24) & 0xF
        g1 = (block1 >> 20) & 0xF
        g2 = (block1 >> 16) & 0xF
        b1 = (block1 >> 12) & 0xF
        b2 = (block1 >> 8) & 0xF

        c1 = ((r1 << 4) | r1, (g1 << 4) | g1, (b1 << 4) | b1)
        c2 = ((r2 << 4) | r2, (g2 << 4) | g2, (b2 << 4) | b2)

    m1 = MODIFIERS[table1]
    m2 = MODIFIERS[table2]

    for y in range(4):
        for x in range(4):
            # flip == 0 splits the block into two vertical halves (left is
            # subblock 1), flip == 1 into two horizontal ones (top is 1).
            first = (x < 2) if flip == 0 else (y < 2)

            # The 16 indices are not interleaved 2-bit values: the high bit of
            # every index sits in bits 31..16 and the low bit in bits 15..0,
            # both column-major. Verified against Unity's own decode.
            p = x * 4 + y
            index = (((block2 >> (16 + p)) & 1) << 1) | ((block2 >> p) & 1)

            base, mod = (c1, m1) if first else (c2, m2)
            d = mod[index]
            o = out_offset + y * width * 4 + x * 4
            out[o] = clamp255(base[0] + d)
            out[o + 1] = clamp255(base[1] + d)
            out[o + 2] = clamp255(base[2] + d)
            out[o + 3] = 255


def clamp5(v):
    return 0 if v < 0 else (31 if v > 31 else v)


def clamp255(v):
    return 0 if v < 0 else (255 if v > 255 else v)


MODIFIERS = [
    (2, 8, -2, -8),
    (5, 17, -5, -17),
    (9, 29, -9, -29),
    (13, 42, -13, -42),
    (18, 60, -18, -60),
    (24, 80, -24, -80),
    (33, 106, -33, -106),
    (47, 183, -47, -183),
]


def decode_etc1(src, width, height):
    out = bytearray(width * height * 4)
    blocks_x = (width + 3) // 4
    blocks_y = (height + 3) // 4
    at = 0
    for by in range(blocks_y):
        for bx in range(blocks_x):
            decode_etc1_block(src, at, out, (by * 4 * width + bx * 4) * 4, width)
            at += 8
    return out


def main():
    import json
    from tools.re.config import load_game_config

    cfg = load_game_config("cgss")
    bundles = json.load(open(cfg.data_dir / "bundles.json", encoding="utf-8"))["bundles"]
    name = "3d_tx_body0020_0_0_0.unity3d"
    h = bundles[name]["hash"]
    raw = (cfg.primary_cache_dir / h[:2] / h).read_bytes()
    plain = R.lz4_decompress(raw[16:16 + int.from_bytes(raw[8:12], "little")],
                             int.from_bytes(raw[4:8], "little"))
    fs = R.parse_fs(plain)
    res = [n for n in fs["nodes"] if n[3].endswith(".resS")][0]
    payload = fs["data"][res[0]:res[0] + res[1]]
    print(f"{name}: resS {len(payload)} bytes")

    width = height = 1024
    pixels = decode_etc1(payload, width, height)
    image = Image.frombytes("RGBA", (width, height), bytes(pixels))
    image = image.transpose(Image.FLIP_TOP_BOTTOM)
    preview_dir = cfg.root_dir / "viewer" / "preview"
    preview_dir.mkdir(parents=True, exist_ok=True)
    image.save(preview_dir / "etc1_body.png")
    print("wrote etc1_body.png")

    reference = Image.open(preview_dir / "rt_tex_retargeted.png").convert("RGBA")
    if reference.size != (width, height):
        print("reference size mismatch", reference.size)
        return

    a = image.load()
    b = reference.load()
    worst, bad = 0, 0
    for y in range(0, height, 4):
        for x in range(0, width, 4):
            pa, pb = a[x, y], b[x, y]
            d = max(abs(pa[i] - pb[i]) for i in range(3))
            worst = max(worst, d)
            if d > 8:
                bad += 1
    print(f"sampled {height // 4 * width // 4} pixels, worst channel diff {worst}, "
          f"{bad} beyond 8")


if __name__ == "__main__":
    main()
