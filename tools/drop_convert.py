#!/usr/bin/env python3
"""Drag & drop entry point: convert any dropped .cysp files/folders to .skel.

Called by DRAG_DROP_convert.bat with %* = dropped paths.
"""
import os, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import cysp2skel


def main(argv):
    if not argv:
        print("Drag .cysp files (or a folder containing them) onto DRAG_DROP_convert.bat")
        return 1
    inputs = list(cysp2skel.iter_inputs(argv))
    if not inputs:
        print("No .cysp files found in the dropped items.")
        return 1
    print("%d cysp file(s) found\n" % len(inputs))
    ok = 0
    for src in inputs:
        out_dir = os.path.dirname(src) or "."
        try:
            res = cysp2skel.convert(src, out_dir)
        except Exception as e:
            print("ERROR", os.path.basename(src), repr(e))
            continue
        if res is None:
            print("not a cysp container:", os.path.basename(src))
            continue
        ok += 1
        print("%-6s %-24s -> %-26s %2d anims %s" % (
            res["kind"], os.path.basename(src), os.path.basename(res["out"]),
            len(res["animations"]), ("(base %s)" % res["base"]) if res.get("base") else ""))
    print("\n%d converted. .skel files land next to their .cysp." % ok)
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    finally:
        try:
            input("\n[Enter] to close...")
        except EOFError:
            pass
