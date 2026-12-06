#!/usr/bin/env python3
"""cysp -> .skel converter (Cygames Spine 2.1.27C container).

Container layout (reverse-engineered from libil2cpp.so Spine/SkeletonBinary fork):
  0x00  magic "cysp"
  0x04  u32 = 0
  0x08  u32 = 1
  0x0C  u32 count            (number of table records)
  0x10  16 reserved bytes
  0x20  count * 32-byte records: (u64 start, u64 size, u64 flag, u64 pad)
        record 0 with flag==0 marks a skeleton blob of `size` bytes
        flag==1 records are animation chunks (`size` bytes each)
  0x20+count*32 .. EOF   payload: [skeleton blob] + animation chunks, contiguous

Each animation chunk = varint strlen + name + Spine 2.1 timeline data.
The table's `start` fields are unreliable; chunks tile the payload in order by size.

Output .skel = skeleton blob + varint(nAnimations) + animation chunks
(spine binary format expects the animation count varint between the two).

Usage:
  python tools/cysp2skel.py <file.cysp|dir>... [-o OUT_DIR] [--no-merge] [--raw]
"""
import argparse, json, os, struct, sys


def read_varint(n):
    out = b""
    while True:
        b = n & 0x7F
        n >>= 7
        out += bytes([b | (0x80 if n else 0)])
        if not n:
            return out


def parse_cysp(data):
    if len(data) < 0x20 or data[:4] != b"cysp":
        return None
    count = struct.unpack_from("<I", data, 0x0C)[0]
    table_end = 0x20 + count * 32
    if table_end > len(data):
        return None
    recs = [struct.unpack_from("<4Q", data, 0x20 + 32 * i) for i in range(count)]
    skel_len = recs[0][1] if recs and recs[0][2] == 0 else 0
    payload = data[table_end:]
    off = skel_len
    chunks = []
    first = 1 if skel_len else 0
    for start, size, flag, _pad in recs[first:]:
        if off + size > len(payload) or off >= len(payload):
            return None
        n = payload[off]
        name = payload[off + 1:off + 1 + n].decode("ascii", "replace")
        chunks.append({"name": name, "offset": off, "size": size})
        off += size
    return {
        "count": count, "table_end": table_end, "skel_len": skel_len,
        "chunks": chunks, "payload": payload, "walk_end": off,
    }


def build_skel(parsed):
    """skeleton blob + animation count varint + animation chunks (game-ordered)."""
    skel = parsed["payload"][:parsed["skel_len"]]
    anims = parsed["payload"][parsed["skel_len"]:parsed["walk_end"]]
    tail = parsed["payload"][parsed["walk_end"]:]  # normally empty
    return skel + read_varint(len(parsed["chunks"])) + anims + tail


def find_base_skel(cysp_path, name):
    """Animation packs merge onto the room/bus skeleton that shares their N/S variant."""
    stem = os.path.splitext(name)[0]
    variant = "S" if stem.endswith("S") else "N"
    if stem.startswith("SPBus"):
        base = f"SPBusSkeleton{variant}.cysp"
    else:
        base = f"SPSkeleton{variant}.cysp"
    here = os.path.dirname(cysp_path)
    # same dir first, then this toolkit's own export dir (base always lives there)
    fallback = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                            os.pardir, "work", "export", "text")
    for cand in (os.path.join(here, base), os.path.join(fallback, base)):
        if os.path.exists(cand):
            return cand
    return None


def convert(path, out_dir, merge=True, raw=False):
    name = os.path.basename(path)
    with open(path, "rb") as f:
        data = f.read()
    parsed = parse_cysp(data)
    if parsed is None:
        return None
    anim_names = [c["name"] for c in parsed["chunks"]]
    if parsed["skel_len"] or raw:
        blob = data[parsed["table_end"]:] if raw else build_skel(parsed)
        out = os.path.join(out_dir, os.path.splitext(name)[0] + ".skel")
        with open(out, "wb") as f:
            f.write(blob)
        return {"in": path, "out": out, "kind": "skeleton", "animations": anim_names}
    # animation-only pack
    if merge:
        base = find_base_skel(path, name)
        if base:
            bdata = open(base, "rb").read()
            bparsed = parse_cysp(bdata)
            if bparsed and bparsed["skel_len"]:
                blob = bparsed["payload"][:bparsed["skel_len"]]
                blob += read_varint(len(parsed["chunks"]))
                blob += parsed["payload"][:parsed["walk_end"]]
                out = os.path.join(out_dir, os.path.splitext(name)[0] + ".skel")
                with open(out, "wb") as f:
                    f.write(blob)
                return {"in": path, "out": out, "kind": "merged", "base": os.path.basename(base),
                        "animations": anim_names}
    out = os.path.join(out_dir, os.path.splitext(name)[0] + ".anim")
    with open(out, "wb") as f:
        f.write(parsed["payload"][:parsed["walk_end"]])
    return {"in": path, "out": out, "kind": "animation-pack", "animations": anim_names}


def iter_inputs(args):
    for a in args:
        if os.path.isdir(a):
            for dp, _d, fs in os.walk(a):
                for fn in fs:
                    if fn.lower().endswith(".cysp"):
                        yield os.path.join(dp, fn)
        elif a.lower().endswith(".cysp"):
            yield a
        else:
            print("skip (not .cysp):", a)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("inputs", nargs="+", help=".cysp files or directories")
    ap.add_argument("-o", "--out", default=None, help="output dir (default: alongside input)")
    ap.add_argument("--no-merge", action="store_true", help="do not merge animation packs with base skeleton")
    ap.add_argument("--raw", action="store_true", help="payload verbatim (no animation-count varint)")
    a = ap.parse_args()
    for src in iter_inputs(a.inputs):
        out_dir = a.out or os.path.dirname(src) or "."
        os.makedirs(out_dir, exist_ok=True)
        try:
            res = convert(src, out_dir, merge=not a.no_merge, raw=a.raw)
        except Exception as e:
            print("ERROR", src, repr(e))
            continue
        if res is None:
            print("not a cysp container:", src)
            continue
        print("%-6s %-26s -> %-28s %2d anims %s" % (
            res["kind"], os.path.basename(src), os.path.basename(res["out"]),
            len(res["animations"]), ("(base %s)" % res["base"]) if res.get("base") else ""))


if __name__ == "__main__":
    main()
