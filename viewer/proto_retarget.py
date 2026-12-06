#!/usr/bin/env python3
"""Prototype of the Android->Windows bundle retarget that BundlePlatform.cs will port.

Plain UnityFS layout for the CGSS bundles (archive version 7):

    "UnityFS\0" | u32be version | cstr unityVersion | cstr unityRevision
    | i64be size | u32be infoCompressed | u32be infoRaw | u32be flags
    | pad to 16 | blocksInfo | block data

Every integer from the signature on is big-endian, including the blocksInfo and
the first fields of each serialized file. The blocks themselves are already
stored uncompressed (flag 0x40), so the retarget only rewrites the blocksInfo
and patches one int per serialized file.
"""
import struct
import sys


def cstr(d, p):
    e = d.index(b"\0", p)
    return d[p:e].decode("utf-8", "replace"), e + 1


def lz4_decompress(src, size):
    import lz4.block
    return lz4.block.decompress(src, uncompressed_size=size)


def parse_fs(d):
    assert d[:7] == b"UnityFS", d[:7]
    p = 8
    ver = struct.unpack_from(">I", d, p)[0]; p += 4
    uv, p = cstr(d, p)
    ur, p = cstr(d, p)
    size_off = p
    total, = struct.unpack_from(">q", d, p); p += 8
    sizes_off = p
    ic, iu, flags = struct.unpack_from(">III", d, p); p += 12
    if ver >= 7:
        p = (p + 15) & ~15
    info_start = p
    comp = flags & 0x3F
    info = lz4_decompress(d[p:p + ic], iu) if comp else d[p:p + ic]
    assert len(info) == iu, (len(info), iu)
    q = p + ic

    ip = 0
    hash16 = info[ip:ip + 16]; ip += 16
    nblocks, = struct.unpack_from(">i", info, ip); ip += 4
    blocks = []
    for _ in range(nblocks):
        us, cs, fl = struct.unpack_from(">IIH", info, ip); ip += 10
        blocks.append((us, cs, fl))
    nnodes, = struct.unpack_from(">i", info, ip); ip += 4
    nodes = []
    for _ in range(nnodes):
        off, size, nfl = struct.unpack_from(">qqI", info, ip); ip += 20
        path, ip = cstr(info, ip)
        nodes.append([off, size, nfl, path])

    data = bytearray()
    for us, cs, fl in blocks:
        chunk = d[q:q + cs]; q += cs
        data += lz4_decompress(chunk, us) if (fl & 0x3F) else chunk
    assert len(data) == sum(b[0] for b in blocks), (len(data), blocks)

    return dict(ver=ver, uv=uv, ur=ur, total=total, flags=flags, hash16=hash16,
                blocks=blocks, nodes=nodes, data=bytes(data),
                size_off=size_off, sizes_off=sizes_off, info_start=info_start,
                data_start=q)


def sf_platform_offset(buf, base):
    """Return (platform_offset, platform, sf_version) for the file at `base`.

    The first 16 bytes and the version>=22 extended block are big-endian
    because they are read before the file's own endian byte; everything after
    is in the file's endianness.
    """
    ms, fsize, ver, doff = struct.unpack_from(">IIII", buf, base)
    p = base + 16
    if ver >= 9:
        little = buf[p] == 0
        p += 4
        if ver >= 22:
            p += 28
    else:
        little = True
    uv, p = cstr(buf, p)
    fmt = "<i" if little else ">i"
    tp, = struct.unpack_from(fmt, buf, p)
    return p, tp, ver, uv, fmt


def retarget(plain, platform):
    fs = parse_fs(plain)
    data = bytearray(fs["data"])
    patched = []
    for off, size, nfl, path in fs["nodes"]:
        if path.endswith(".resS") or path.endswith(".resource"):
            continue
        tp_off, tp, ver, uv, fmt = sf_platform_offset(data, off)
        struct.pack_into(fmt, data, tp_off, platform)
        patched.append((path, f"v{ver} uv={uv} platform {tp} -> {platform} at +{tp_off}"))

    info = bytearray(fs["hash16"])
    info += struct.pack(">i", len(fs["blocks"]))
    for us, cs, fl in fs["blocks"]:
        info += struct.pack(">IIH", us, us, 0x40)
    info += struct.pack(">i", len(fs["nodes"]))
    for off, size, nfl, path in fs["nodes"]:
        info += struct.pack(">qqI", off, size, nfl) + path.encode() + b"\0"

    hdr = bytearray(plain[:fs["info_start"]])
    struct.pack_into(">q", hdr, fs["size_off"], fs["info_start"] + len(info) + len(data))
    struct.pack_into(">III", hdr, fs["sizes_off"], len(info), len(info), 0x40)
    return bytes(hdr) + bytes(info) + bytes(data), patched


def main():
    import json
    from pathlib import Path
    repo_root = Path(__file__).resolve().parents[1]
    if str(repo_root) not in sys.path:
        sys.path.insert(0, str(repo_root))
    from tools.re.config import load_game_config
    cfg = load_game_config("cgss")

    bundles = json.load(open(cfg.data_dir / "bundles.json", encoding="utf-8"))["bundles"]
    names = sys.argv[1:] or ["3d_chara_head_0020_9001.unity3d"]
    for name in names:
        h = bundles[name]["hash"]
        raw = (cfg.primary_cache_dir / h[:2] / h).read_bytes()
        raw_size = int.from_bytes(raw[4:8], "little")
        comp_size = int.from_bytes(raw[8:12], "little")
        plain = lz4_decompress(raw[16:16 + comp_size], raw_size)
        print(f"{name}: plain {len(plain)}")

        fs = parse_fs(plain)
        print(f"  archive v{fs['ver']} uv={fs['uv']} ur={fs['ur']} flags=0x{fs['flags']:X} "
              f"blocks={fs['blocks']}")
        for n in fs["nodes"]:
            print(f"  node {n[3]} off={n[0]} size={n[1]} flags={n[2]}")

        out, patched = retarget(plain, 19)
        for path, note in patched:
            print("  ", path, "->", note)
        stem = name.replace(".unity3d", "")
        path = cfg.root_dir / "viewer" / "proto_out" / f"{stem}.unity3d"
        Path(path).parent.mkdir(parents=True, exist_ok=True)
        Path(path).write_bytes(out)
        print(f"rewrote {len(out)} bytes -> {path}")

        import UnityPy
        env = UnityPy.load(out)
        for sf in env.files.values():
            if not hasattr(sf, "objects"):
                continue
            print("readback platform", sf._m_target_platform, "version", sf.header.version,
                  "uv", sf.unity_version)
            counts = {}
            for obj in sf.objects.values():
                counts[obj.type.name] = counts.get(obj.type.name, 0) + 1
            print("objects", counts)


if __name__ == "__main__":
    main()
