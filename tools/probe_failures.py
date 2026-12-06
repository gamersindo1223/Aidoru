#!/usr/bin/env python3
"""probe_failures.py -- why does Hex-Rays return nothing for a method?

    set PYTHONPATH=<ida_install>/idalib/python
    python -I tools/probe_failures.py --db <dump_kit_dir>/libil2cpp.i64

Takes the first N entries of hexrays/_failures.json and, for each, reports what
the function looks like (flags, size, how much of it IDA has decoded as code)
and then tries three escalating repairs, printing whether each one produced a
body:

  1. plain decompile          -- the exporter's current attempt
  2. plan_and_wait + decompile -- decode/analyse the bytes first; a function
                                  created by add_func() on un-analysed bytes has
                                  no instruction stream for Hex-Rays to lift
  3. mark_cfunc_dirty + retry  -- discard a cached failed decompilation

Whatever stage first succeeds is the fix for the exporter. Only a failure at all
three means the method genuinely has no body to recover.
"""
import argparse
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DUMP_DIR = os.environ.get("CGSS_DUMP_KIT_DIR", os.path.join(REPO_ROOT, "work", "dump_kit"))
FAILURES = os.path.join(DUMP_DIR, "hexrays", "_failures.json")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--db", default=os.path.join(DUMP_DIR, "libil2cpp.i64"))
    ap.add_argument("--limit", type=int, default=12)
    ap.add_argument("--only", default="", help="probe just this RVA (0x...)")
    a = ap.parse_args()

    if not os.path.exists(FAILURES):
        sys.exit(f"no failure log yet: {FAILURES}")
    data = json.load(open(FAILURES, encoding="utf-8"))
    recs = data.get("failures") or []
    if a.only:
        recs = [r for r in recs if (r.get("rva") or "").lower() == a.only.lower()]
    recs = recs[:a.limit]
    if not recs:
        sys.exit("nothing to probe")

    import idapro
    import ida_bytes
    import ida_funcs
    import ida_hexrays
    import ida_auto

    print(f"opening {a.db} ...", flush=True)
    rc = idapro.open_database(a.db, run_auto_analysis=False)
    print(f"open rc={rc} functions={ida_funcs.get_func_qty()}", flush=True)
    if rc != 0:
        sys.exit("open failed")

    def decomp(rva):
        """(text, err) -- err carries the message IDA otherwise swallows."""
        try:
            cf = ida_hexrays.decompile(rva)
            return (str(cf) if cf is not None else None), None
        except Exception as exc:  # noqa: BLE001 -- IDA raises bare Exception
            msg = str(exc) or repr(exc)
            return None, f"{type(exc).__name__}: {msg[:160]}"

    # The exporter never saves the database, so a fresh open has only the 305
    # functions the .i64 shipped with. Recreate the missing ones exactly as the
    # exporter does, or every probe would just report "no function".
    index = json.load(open(os.path.join(DUMP_DIR, "il2cpp_index.json"),
                           encoding="utf-8"))
    rvas = sorted({e["rva"] for e in index if e.get("rva")})
    next_rva = {}
    for i, r in enumerate(rvas):
        next_rva[r] = rvas[i + 1] if i + 1 < len(rvas) else None

    def ensure_func(rva):
        fn = ida_funcs.get_func(rva)
        if fn is not None and fn.start_ea != rva:
            try:
                ida_funcs.set_func_end(fn.start_ea, rva)
            except Exception:
                pass
            fn = ida_funcs.get_func(rva)
        if fn is None or fn.start_ea != rva:
            for use_end in (True, False):
                try:
                    if use_end and next_rva.get(rva):
                        ida_funcs.add_func(rva, next_rva[rva])
                    else:
                        ida_funcs.add_func(rva)
                except Exception:
                    pass
                fn = ida_funcs.get_func(rva)
                if fn is not None and fn.start_ea == rva:
                    break
        return fn

    try:
        for r in recs:
            rva = int(r["rva"], 16)
            fn = ensure_func(rva)
            print("=" * 74)
            print(f"{r['full']}  @0x{rva:X}")
            if fn is None:
                print("  no function")
                continue
            size = fn.end_ea - fn.start_ea
            # How much of the range IDA has actually decoded as instructions.
            sample = range(fn.start_ea, min(fn.end_ea, fn.start_ea + 0x400), 4)
            code = sum(1 for ea in sample
                       if ida_bytes.is_code(ida_bytes.get_flags(ea)))
            print(f"  size={size} flags=0x{fn.flags:X} start=0x{fn.start_ea:X} "
                  f"code_words={code}/{len(list(sample))}")

            text, err = decomp(rva)
            print(f"  1 plain           : {'ok %d chars' % len(text) if text else 'none'} {err or ''}")
            if text:
                continue

            try:
                ida_auto.plan_and_wait(fn.start_ea, fn.end_ea)
            except Exception as exc:  # noqa: BLE001
                print(f"     plan_and_wait raised {type(exc).__name__}: {exc}")
            text, err = decomp(rva)
            print(f"  2 plan_and_wait   : {'ok %d chars' % len(text) if text else 'none'} {err or ''}")
            if text:
                continue

            try:
                ida_hexrays.mark_cfunc_dirty(rva, False)
            except Exception:
                pass
            text, err = decomp(rva)
            print(f"  3 cfunc_dirty     : {'ok %d chars' % len(text) if text else 'none'} {err or ''}")
    finally:
        idapro.close_database(save=False)


if __name__ == "__main__":
    main()
