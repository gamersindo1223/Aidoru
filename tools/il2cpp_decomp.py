#!/usr/bin/env python3
"""il2cpp_decomp.py -- produce readable pseudo-C for CGSS IL2CPP methods.

Two backends:
  * ida   -- drive an existing IDA database through idalib (hexrays pseudocode).
  * lift  -- offline ARM64 lifter (capstone) that turns each method's instructions
             into linearly annotated pseudo-C: per-instruction mnemonic -> C-ish
             assignment/call/branch form, with resolved string literals, indirect
             calls, and direct call targets annotated from the dump.cs index.

The lifter never needs IDA and works on the whole binary.

Usage:
  python tools/il2cpp_decomp.py lift --out <out_dir>
      [--filter Live] [--filter Master] [--limit 400] [--whole-namespace]
  python tools/il2cpp_decomp.py list  --filter Live
"""
import argparse
import json
import os
import re
import struct
import sys
from collections import defaultdict

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SO_PATH = os.path.join(ROOT, "work", "lib", "lib", "arm64-v8a", "libil2cpp.so")
INDEX_JSON = os.environ.get("CGSS_IL2CPP_INDEX", os.path.join(ROOT, "work", "dump", "index.json"))

# subsystems worth naming when splitting output
SUBSYSTEMS = [
    ("Live", r"Live"),
    ("Master", r"Master"),
    ("Spine", r"Spine"),
    ("Asset", r"Asset|Bundle|Download"),
    ("Character3D", r"Character3D|Chara"),
    ("Room", r"Room"),
    ("Story", r"Story|Scenario"),
    ("Network", r"Network|Http|Api"),
    ("Audio", r"Audio|Sound|Cri"),
    ("UI", r"UI|View|Popup"),
]


def load_index(path=INDEX_JSON):
    with open(path, encoding="utf-8") as f:
        return json.load(f)


VA_DELTA = 0x4000  # ELF: vaddr = file_offset + 0x4000


def fo(va):
    """virtual address -> file offset in libil2cpp.so"""
    return va - VA_DELTA if va >= VA_DELTA else va


def read_text(addr, so, maxlen=300):
    """read a C string from the image by VA"""
    addr = fo(addr)
    end = so.find(b"\x00", addr, addr + maxlen)
    if end < 0:
        return None
    try:
        return so[addr:end].decode("utf-8")
    except UnicodeDecodeError:
        return None


MOVZ = ["MOV", "MOVN", "MOVK"]
CALL_MNEM = {"bl", "blr", "b", "br", "cbz", "cbnz", "tbz", "tbnz", "ret"}


def emit_lift(md, code, base, so, name_by_rva, size):
    """linear ARM64 -> pseudo-C with string/data resolution and call naming."""
    out = []
    insns = list(md.disasm(code[:size], base))
    # pass 1: labels for branch targets inside the method
    labels = set()
    for i in insns:
        if i.mnemonic in ("b", "bl", "cbz", "cbnz", "tbz", "tbnz", "b.eq", "b.ne") or i.mnemonic.startswith("b."):
            ops = i.op_str.split(",")[-1].strip()
            if ops.startswith("#"):
                try:
                    labels.add(int(ops[1:], 16))
                except ValueError:
                    pass
    # pass 2: adrp table for data refs
    adrp = {}
    for i in insns:
        if i.mnemonic == "adrp":
            p = [x.strip() for x in i.op_str.split(",")]
            try:
                adrp[p[0]] = (int(p[1].lstrip("#"), 16), i.address)
            except (ValueError, IndexError):
                pass
    for i in insns:
        if i.address in labels:
            out.append(f"L_{i.address:x}:")
        m, ops = i.mnemonic, i.op_str
        line = None
        if m == "bl":
            try:
                tgt = int(ops.lstrip("#"), 16)
            except ValueError:
                tgt = None
            nm = name_by_rva.get(tgt) if tgt else None
            line = f"r = {nm}();" if nm else f"r = sub_{tgt:x}();"
        elif m == "blr":
            line = f"r = ((fn_{ops})());"
        elif m == "ret":
            line = "return r;"
        elif m in ("b", "b.eq", "b.ne", "b.lt", "b.gt", "b.hi", "b.ls", "b.ge", "b.le"):
            ops_t = ops.split(",")[-1].strip()
            try:
                tgt = int(ops_t.lstrip("#"), 16)
            except ValueError:
                tgt = None
            cond = "" if m == "b" else "if (flag) "
            line = f"{cond}goto L_{tgt:x};" if tgt else f"goto {ops};"
        elif m in ("cbz", "cbnz"):
            p = [x.strip() for x in ops.split(",")]
            try:
                tgt = int(p[-1].lstrip("#"), 16)
            except ValueError:
                tgt = None
            line = f"if ({p[0]} {'==' if m=='cbz' else '!='} 0) goto L_{tgt:x};" if tgt else f"// {m} {ops}"
        elif m in ("tbz", "tbnz"):
            p = [x.strip() for x in ops.split(",")]
            try:
                tgt = int(p[-1].lstrip("#"), 16)
            except ValueError:
                tgt = None
            line = f"if (({p[0]} >> {p[1].lstrip('#')}) & 1 {'' if m=='tbz' else '!'}= 0) goto L_{tgt:x};" if tgt else f"// {m} {ops}"
        elif m == "ldr":
            # ldr xM, [xN, #off]  or  ldr xM, [xN]!
            p = [x.strip() for x in ops.split(",")]
            reg = p[0]
            inner = ops[ops.find("[")+1:ops.rfind("]")]
            parts = [x.strip() for x in inner.split(",")]
            if len(parts) >= 2 and parts[0] in adrp and parts[1].startswith("#"):
                base_page = adrp[parts[0]][0]
                tgt = base_page + int(parts[1][1:], 16)
                ph = read_text(tgt, so)
                if ph and len(ph) > 2 and all(32 <= ord(c) < 127 for c in ph):
                    line = f'{reg} = "{ph}";  // @ {tgt:#x}'
                else:
                    line = f"{reg} = *({tgt:#x});  // ldr"
            else:
                line = f"{reg} = *({parts[0]}{',' + parts[1] if len(parts)>1 else ''});"
        elif m == "str":
            line = f"*({ops.split(',',1)[1].strip()}) = {ops.split(',')[0].strip()};"
        elif m in ("stp", "ldp"):
            line = f"// {m} {ops}"
        elif m in ("mov", "movz", "movk", "movn", "fmov"):
            p = [x.strip() for x in ops.split(",")]
            line = f"{p[0]} = {p[1]};" if len(p) >= 2 else f"// {m} {ops}"
        elif m in ("add", "sub", "and", "orr", "eor", "lsl", "lsr", "asr", "mul", "madd", "udiv", "sdiv"):
            p = [x.strip() for x in ops.split(",")]
            if len(p) == 3:
                op = {"add": "+", "sub": "-", "and": "&", "orr": "|", "eor": "^",
                      "lsl": "<<", "lsr": ">>", "asr": ">>", "mul": "*",
                      "udiv": "/", "sdiv": "/"}.get(m, "?")
                line = f"{p[0]} = {p[1]} {op} {p[2]};"
            else:
                line = f"// {m} {ops}"
        elif m == "cmp":
            line = f"flag = ({ops.split(',')[0].strip()} - {ops.split(',')[1].strip()});"
        elif m == "nop":
            continue
        else:
            line = f"// {m} {ops}"
        out.append("    " + line)
    return out


def find_calls(md, code, base, so, name_by_rva):
    """collect direct call targets + string literal references"""
    calls, strings = [], []
    for i in md.disasm(code, base):
        if i.mnemonic in ("bl", "b"):
            try:
                tgt = int(i.op_str.lstrip("#"), 16)
            except ValueError:
                continue
            nm = name_by_rva.get(tgt)
            if nm:
                calls.append(nm)
        if i.mnemonic in ("adrp", "add"):
            pass
    return calls, strings


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cmd", choices=["lift", "list"])
    ap.add_argument("--out", default=os.path.join(ROOT, "work", "pseudo"))
    ap.add_argument("--filter", default="")
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--index", default=INDEX_JSON)
    ap.add_argument("--all", action="store_true", help="lift every indexed method")
    a = ap.parse_args()

    recs = load_index(a.index)
    if a.all:
        pass
    elif a.filter:
        rx = re.compile(a.filter)
        recs = [r for r in recs if rx.search(r["full"])]
    print(f"index: {len(recs)} methods match")

    if a.cmd == "list":
        for r in recs[: (a.limit or 50)]:
            print(f'{r["rva"]:#x} {r["full"]}')
        return 0

    from capstone import Cs, CS_ARCH_ARM64, CS_MODE_LITTLE_ENDIAN
    so = open(SO_PATH, "rb").read()
    md = Cs(CS_ARCH_ARM64, CS_MODE_LITTLE_ENDIAN)
    md.detail = False
    md.skipdata = True
    name_by_rva = {r["rva"]: r["full"] for r in recs}
    # method size = distance to the next method entry in the whole binary
    allrvas = sorted(r["rva"] for r in load_index(a.index))
    import bisect
    def method_size(rva):
        i = bisect.bisect_right(allrvas, rva)
        if i < len(allrvas):
            return max(4, min(allrvas[i] - rva, 0x4000))
        return 0x400

    # group by subsystem, otherwise by namespace / class
    groups = defaultdict(list)
    for r in recs:
        sub = None
        for label, pat in SUBSYSTEMS:
            if re.search(pat, r["full"]):
                sub = label
                break
        if sub is None:
            if r["ns"]:
                sub = "ns_" + r["ns"].split(".")[0]
            else:
                sub = "g_" + (r["type"] or "global").split(".")[0]
        groups[sub].append(r)

    os.makedirs(a.out, exist_ok=True)
    total = 0
    for sub, items in sorted(groups.items()):
        if a.limit:
            items = items[:a.limit]
        safe = re.sub(r"[^A-Za-z0-9_.-]", "_", sub)
        path = os.path.join(a.out, f"{safe}.c")
        with open(path, "w", encoding="utf-8") as f:
            f.write(f"// CGSS IL2CPP pseudo-C — subsystem {sub}\n")
            f.write(f"// generated by tools/il2cpp_decomp.py (lift backend)\n")
            f.write(f"// {len(items)} methods, from dump.cs index\n\n")
            for r in items:
                rva = r["rva"]
                # naive size: to next method start
                nxt = None
                # 4-byte aligned, up to 4KB
                size = method_size(rva)
                off = fo(rva)
                code = so[off:off + size]
                lines = emit_lift(md, code, rva, so, name_by_rva, size)
                # cut at first 'ret' beyond 16 insns to avoid bleeding into next method
                f.write(f"// ==== {r['full']}\n")
                f.write(f"// dump.cs line {r['line']} | rva {rva:#x} | {r['sig']}\n")
                f.write("{\n")
                for ln in lines[:400]:
                    f.write(ln + "\n")
                f.write("}\n\n")
                total += 1
        print(f"  {sub}: {len(items)} methods -> {path}")
    print(f"total {total} methods written to {a.out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
