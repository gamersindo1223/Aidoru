"""01_unpack.py — resolve asset name(s) from the manifest to CDN cache files
and write the raw UnityFS bundle(s) to decode/out/unpacked/.

Usage: python decode/01_unpack.py 3d_stage_1001_hq.unity3d 3d_md_body3108_hq.unity3d
"""
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 1
    out = common.ensure_out("unpacked")
    for name in sys.argv[1:]:
        p = common.resolve(name)
        if not p:
            print("MISSING", name)
            continue
        raw = open(p, "rb").read()
        dst = os.path.join(out, os.path.splitext(os.path.basename(name))[0] + ".unity3d")
        if raw[:4] == b"UnityFS":
            data = raw
        else:
            import struct, lz4.block
            raw_size, _, method = struct.unpack_from("<III", raw, 4)
            data = raw[16:] if method == 0 else lz4.block.decompress(raw[16:], uncompressed_size=raw_size)
        open(dst, "wb").write(data)
        print(f"{name} -> {dst} ({len(data):,} B, magic {data[:8]})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
