#!/usr/bin/env python3
"""Decrypt/unpack one game asset file.

Detection:
  16-byte header (100, raw, comp, 1) + LZ4 block -> UnityFS bundle
  "UnityFS"                                     -> already plain, copied
  "@UTF"                                        -> CRI ACB (not encrypted), copied
  "SQLite format 3"                             -> DB, copied
Usage: python tools/decrypt.py <in> <out>
"""
import argparse, os, struct

import lz4.block as lz4block

HDR = struct.Struct("<IIII")


def decrypt(data: bytes) -> tuple[bytes, str]:
    if len(data) > 16:
        magic, raw, comp, method = HDR.unpack_from(data)
        if magic == 100 and method == 1 and comp + 16 <= len(data):
            out = lz4block.decompress(data[16:16 + comp], uncompressed_size=raw)
            if len(out) == raw and out[:7] == b"UnityFS":
                return out, "lz4-unityfs"
    head = data[:16]
    if head[:7] == b"UnityFS":
        return data, "unityfs"
    if head[:4] == b"@UTF":
        return data, "acb"
    if head[:15] == b"SQLite format 3":
        return data, "sqlite"
    return data, "unknown"


def main():
    ap = argparse.ArgumentParser(description="Decrypt/unpack one game asset file.")
    ap.add_argument("src")
    ap.add_argument("dst")
    a = ap.parse_args()
    src, dst = a.src, a.dst
    data = open(src, "rb").read()
    out, kind = decrypt(data)
    os.makedirs(os.path.dirname(os.path.abspath(dst)), exist_ok=True)
    open(dst, "wb").write(out)
    print(f"{src}: {kind} {len(data)} -> {len(out)} bytes -> {dst}")


if __name__ == "__main__":
    main()
