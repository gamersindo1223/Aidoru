#!/usr/bin/env python3
"""diag_addfunc.py -- can we materialise functions from the RVA index?

The saved database contains the code but almost no function definitions (305,
all C++ runtime stubs), so Hex-Rays refuses every method RVA. This probe tries
the three ways to fix that and reports which one actually yields pseudocode:

  A. add_func(ea)                    -- let IDA find the end
  B. add_func(ea, next_rva)          -- trust the index's ordering for the end
  C. auto-analysis over the segment  -- let the ARM analyser find everything
"""
import json
import os
import sys
import time

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DUMP_DIR = os.environ.get("CGSS_DUMP_KIT_DIR", os.path.join(REPO_ROOT, "work", "dump_kit"))
DB = os.path.join(DUMP_DIR, "libil2cpp.i64")
INDEX = os.path.join(DUMP_DIR, "il2cpp_index.json")

import idapro
import ida_funcs
import ida_hexrays
import ida_bytes
import ida_auto
import ida_segment

entries = json.load(open(INDEX, encoding="utf-8"))
entries.sort(key=lambda e: e.get("rva") or e.get("va") or 0)

# pick methods with real bodies: skip the <>c__DisplayClass stubs that failed before
samples = []
for i, e in enumerate(entries):
    rva = e.get("rva")
    if not rva or "get_" not in (e.get("name") or ""):
        continue
    nxt = None
    for j in range(i + 1, min(i + 40, len(entries))):
        r2 = entries[j].get("rva")
        if r2 and r2 > rva:
            nxt = r2
            break
    samples.append((e.get("full"), rva, nxt))
    if len(samples) >= 12:
        break

print(f"opening {DB} ...", flush=True)
rc = idapro.open_database(DB, run_auto_analysis=False)
print("open rc", rc, "functions before:", ida_funcs.get_func_qty(), flush=True)
print("hexrays:", ida_hexrays.init_hexrays_plugin(), flush=True)

def try_decompile(ea):
    try:
        cf = ida_hexrays.decompile(ea)
        return str(cf) if cf else None
    except Exception as exc:  # noqa: BLE001
        return f"ERR {type(exc).__name__}"

print("\n=== A: add_func(ea) ===", flush=True)
ok = 0
for name, rva, nxt in samples:
    if ida_funcs.get_func(rva) is None:
        ida_funcs.add_func(rva)
    txt = try_decompile(rva)
    good = txt and not txt.startswith("ERR")
    ok += bool(good)
    first = (txt or "").splitlines()[0][:70] if txt else "-"
    print(f"  {name[:44]:44s} func={'Y' if ida_funcs.get_func(rva) else 'N'} "
          f"dec={'Y' if good else 'N'}  {first}")
print(f"A ok {ok}/{len(samples)}", flush=True)

print("\n=== B: add_func(ea, next) for the ones A missed ===", flush=True)
okb = 0
for name, rva, nxt in samples:
    if ida_funcs.get_func(rva):
        continue
    if nxt:
        ida_funcs.add_func(rva, nxt)
    txt = try_decompile(rva)
    good = txt and not txt.startswith("ERR")
    okb += bool(good)
    print(f"  {name[:44]:44s} func={'Y' if ida_funcs.get_func(rva) else 'N'} dec={'Y' if good else 'N'}")
print(f"B ok {okb}", flush=True)

print(f"\nfunctions now: {ida_funcs.get_func_qty()}", flush=True)
print("\nsample pseudocode:", flush=True)
for name, rva, nxt in samples[:3]:
    txt = try_decompile(rva)
    print(f"\n--- {name} @0x{rva:X}")
    print((txt or "<none>")[:700])

idapro.close_database(save=False)
