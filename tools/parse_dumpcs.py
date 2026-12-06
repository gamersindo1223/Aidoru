#!/usr/bin/env python3
"""parse_dumpcs.py - build an RVA -> method index from Il2CppDumper dump.cs.

dump.cs layout:
    // Namespace: Spine
    public class SkeletonBinary // TypeDefIndex: 4975
    {
        // Methods
        // RVA: 0x4F9624C Offset: 0x4F9224C VA: 0x4F9624C
        public void .ctor(Atlas[] atlasArray) { }

Outputs JSON: [{rva, va, ns, type, name, sig, line, full}]

Usage: python tools/parse_dumpcs.py work/dump/dump.cs out.json
"""
import json
import re
import sys

NSP = re.compile(r"^// Namespace: ?(.*)$")
TYPE = re.compile(
    r"^[ \t]*((?:public|private|protected|internal|abstract|sealed|static|partial|readonly|unsafe)\s+)*"
    r"(class|struct|enum|interface)\s+([A-Za-z0-9_.<>`\[\],]+)")
RVA = re.compile(
    r"^[ \t]*// RVA: 0x([0-9A-Fa-f]+)\s+Offset: 0x([0-9A-Fa-f]+)\s+VA: 0x([0-9A-Fa-f]+)")
CALL = re.compile(r"([A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^()]*>)?\s*\(")


def parse(path):
    records = []
    ns = ""
    typ = None
    pending = None
    lineno = 0
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            lineno += 1
            ls = line.rstrip("\n")
            m = NSP.match(ls)
            if m:
                ns = m.group(1).strip()
                continue
            if not ls.startswith("	") and not ls.startswith("//") and not ls.startswith("["):
                m = TYPE.match(ls)
                if m:
                    typ = m.group(3)
                    continue
            m = RVA.match(ls)
            if m:
                pending = (int(m.group(1), 16), int(m.group(3), 16), ns, typ, lineno)
                continue
            if pending and ls.strip() and not ls.strip().startswith("//"):
                sig = ls.strip()
                cm = CALL.search(sig)
                if cm:
                    records.append({
                        "rva": pending[0],
                        "va": pending[1],
                        "ns": pending[2],
                        "type": pending[3],
                        "name": cm.group(1),
                        "sig": sig,
                        "line": pending[4],
                        "full": (pending[2] + "." if pending[2] else "")
                                + (pending[3] + "." if pending[3] else "")
                                + cm.group(1),
                    })
                pending = None
    return records


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 1
    recs = parse(sys.argv[1])
    json.dump(recs, open(sys.argv[2], "w"), indent=0)
    print(f"{len(recs)} methods indexed")
    by = {}
    for r in recs:
        by[r["type"]] = by.get(r["type"], 0) + 1
    for t, n in sorted(by.items(), key=lambda kv: -kv[1])[:15]:
        print(f"  {n:5d}  {t}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
