#!/usr/bin/env python3
"""diag_ida.py -- one-off probe: how do dump.cs RVAs map onto the IDA database?

    set PYTHONPATH=.../idalib/python
    python -I tools/diag_ida.py
"""
import os
import sys

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DUMP_DIR = os.environ.get("CGSS_DUMP_KIT_DIR", os.path.join(REPO_ROOT, "work", "dump_kit"))
DB = os.path.join(DUMP_DIR, "libil2cpp.i64")

PROBES = [
    ("LiveTimelineCamera.get_applyNoise", 0x33C0128),
    ("LiveTimelineCamera.set_applyNoise", 0x33C0130),
    ("LiveDataReplaceUtil.GetTargetLiveDataReplaceData", 0x38DBD2C),
]

import idapro
import ida_funcs
import ida_hexrays
import ida_ida
import ida_name
import ida_bytes
import ida_nalt
import ida_segment

print(f"opening {DB} ...", flush=True)
rc = idapro.open_database(DB, run_auto_analysis=False)
print("open rc", rc)

IMAGEBASE = ida_nalt.get_imagebase()
print("imagebase        :", hex(IMAGEBASE))
print("min/max ea       :", hex(ida_ida.inf_get_min_ea()), hex(ida_ida.inf_get_max_ea()))
print("functions        :", ida_funcs.get_func_qty())

n = 0
for i in range(ida_funcs.get_func_qty()):
    f = ida_funcs.getn_func(i)
    if f:
        print(f"  sample func {hex(f.start_ea)} {ida_name.get_name(f.start_ea)}")
        n += 1
        if n >= 5:
            break

print("hexrays ready    :", ida_hexrays.init_hexrays_plugin())

for name, rva in PROBES:
    print(f"\n--- {name} @0x{rva:X}")
    for base_name, base in (("raw", 0), ("+imagebase", IMAGEBASE)):
        ea = rva + base
        seg = ida_segment.getseg(ea)
        fn = ida_funcs.get_func(ea)
        print(f"  {base_name:11s} ea=0x{ea:X} seg={ida_segment.get_segm_name(seg) if seg else None} "
              f"func={'0x%X' % fn.start_ea if fn else None} "
              f"bytes={ida_bytes.get_bytes(ea, 8).hex() if ida_bytes.get_bytes(ea, 8) else None}")

ea = PROBES[0][1]
try:
    cf = ida_hexrays.decompile(ea)
    print("\ndecompile raw ->", "OK" if cf else None)
    if cf:
        print(str(cf)[:400])
except Exception as exc:
    print("decompile raw raised", type(exc).__name__, exc)

ida_hexrays.close_hexrays_plugin()
idapro.close_database(save=False)
