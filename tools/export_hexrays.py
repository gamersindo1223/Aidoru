#!/usr/bin/env python3
"""export_hexrays.py -- batch Hex-Rays exporter for the CGSS dump, via idalib.

    set PYTHONPATH=<ida_install>/idalib/python
    python -I tools/export_hexrays.py [--limit N] [--group Live,Story] [--list-names]

Writes <dump_kit_dir>/hexrays/<group>.c, one file per namespace
group, in the `// ==== Type.Method` layout the existing pseudo_all/ files use.

Two facts about this database, learned the hard way:

  * It holds the code but almost no function definitions -- 305 C++ runtime
    stubs and nothing else. IDA's auto-analysis was never run on it. Hex-Rays
    refuses any RVA that is not inside a function, so every method must be
    materialised with add_func() first. That is why the `idat -S` batch route
    looked "stuck": it was decompiling nothing, forever.
  * The index is sorted by RVA, so the next entry's RVA is a usable function
    end when add_func() cannot work it out on its own.

The output is real Hex-Rays (`*(_DWORD *)(a1 + 48)`), not the register-level
`lift` backend that produced pseudo_all (`w20 = w1; x19 = x0;`).
"""
import argparse
import json
import os
import re
import sys
import time

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DUMP_DIR = os.environ.get("CGSS_DUMP_KIT_DIR", os.path.join(REPO_ROOT, "work", "dump_kit"))
DB = os.path.join(DUMP_DIR, "libil2cpp.i64")
INDEX = os.path.join(DUMP_DIR, "il2cpp_index.json")
OUT_DIR = os.path.join(DUMP_DIR, "hexrays")
PROGRESS = os.path.join(OUT_DIR, "_progress.txt")
# Every method Hex-Rays could not produce a body for, with the reason. The log
# caps FAIL lines at 20 to stay readable, which made it impossible to tell a
# method that genuinely has no code (abstract, RVA 0) from one Hex-Rays refused;
# only the latter is worth a fallback pass through the lifter.
FAILURES = os.path.join(OUT_DIR, "_failures.json")

# Namespaces the viewer needs first, so a partial run is already useful.
PRIORITY = [
    "Live", "Story", "Character3D", "Master", "Audio", "UI", "Spine",
    "Asset", "Room", "Network", "Stage", "Cutt", "Director", "TempData",
]


# Most CGSS types live in the global namespace (`LiveTimelineCamera`,
# `MasterLiveData`, ...), so a namespace-only grouping would produce thousands of
# one-method files. Bucket those by subsystem instead.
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


def group_of(e):
    ns = (e.get("ns") or "").strip()
    if ns:
        return ns.split(".")[0]
    typ = e.get("type") or ""
    if "." in typ:
        return typ.split(".")[0]
    for g, pat in SUBSYSTEMS:
        if re.search(pat, typ):
            return g
    return "Global"


def safe(g):
    return re.sub(r"[^A-Za-z0-9_]", "_", g) or "Global"


def prio_key(e):
    g = group_of(e)
    try:
        return PRIORITY.index(g)
    except ValueError:
        return len(PRIORITY)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--limit", type=int, default=0)
    ap.add_argument("--group", default="", help="comma list of groups to export")
    ap.add_argument("--list-names", action="store_true")
    ap.add_argument("--no-resume", action="store_true")
    ap.add_argument("--save-db", action="store_true",
                    help="save the database after defining functions (slow, but "
                         "makes every later run start with them already there)")
    ap.add_argument("--failed-only", action="store_true",
                    help="retry only the methods in hexrays/_failures.json")
    ap.add_argument("--db", default=DB,
                    help="database to open; each parallel worker needs its own "
                         "copy because IDA locks the file")
    ap.add_argument("--groups-file", default="",
                    help="file with one group name per line (a parallel "
                         "worker's share); beats --group, which would exceed "
                         "the command-line limit for thousands of names)")
    ap.add_argument("--progress-suffix", default="",
                    help="suffix for _progress/_failures, so parallel workers "
                         "do not overwrite each other's logs")
    a = ap.parse_args()

    # Parallel workers must not append to the same progress/failure files.
    global PROGRESS, FAILURES
    if a.progress_suffix:
        PROGRESS = os.path.join(OUT_DIR, f"_progress{a.progress_suffix}.txt")
        FAILURES = os.path.join(OUT_DIR, f"_failures{a.progress_suffix}.json")

    entries = json.load(open(INDEX, encoding="utf-8"))
    # RVA order gives every method a usable end boundary for add_func().
    entries.sort(key=lambda e: e.get("rva") or e.get("va") or 0)
    next_rva = {}
    for i, e in enumerate(entries):
        rva = e.get("rva") or e.get("va")
        if not rva:
            continue
        nxt = None
        for j in range(i + 1, min(i + 64, len(entries))):
            r2 = entries[j].get("rva") or entries[j].get("va")
            if r2 and r2 > rva:
                nxt = r2
                break
        next_rva[rva] = nxt

    if a.failed_only:
        # Second pass over the methods Hex-Rays refused. The probe showed 4 in 5
        # of them decompile fine when the function is created in a fresh
        # session: the first pass damages its own state by cutting overrunning
        # functions back with set_func_end(), and a function defined inside a
        # region that was just cut does not decompile. Retrying them in RVA
        # order, with nothing else defined, recovers most of them.
        if not os.path.exists(FAILURES):
            sys.exit(f"--failed-only needs {FAILURES}")
        prev = FAILURES.replace(".json", ".prev.json")
        try:
            os.replace(FAILURES, prev)
        except OSError:
            pass
        data = json.load(open(prev, encoding="utf-8"))
        want = {int(r["rva"], 16) for r in data.get("failures") or []
                if r.get("rva")}
        before = len(entries)
        entries = [e for e in entries if (e.get("rva") or e.get("va")) in want]
        print(f"failed-only: {len(entries)} of {before} queued "
              f"(previous log kept as {os.path.basename(prev)})", flush=True)

    if a.list_names:
        from collections import Counter
        c = Counter(group_of(e) for e in entries)
        for g, n in c.most_common():
            print(f"{n:7d}  {g}")
        print(f"{len(entries):7d}  TOTAL")
        return

    only = {g.strip() for g in a.group.split(",") if g.strip()}
    if a.groups_file:
        with open(a.groups_file, encoding="utf-8") as fh:
            only = {ln.strip() for ln in fh if ln.strip()}
    if only:
        entries = [e for e in entries if group_of(e) in only]
    entries.sort(key=prio_key)

    import idapro
    import ida_hexrays
    import ida_funcs

    os.makedirs(OUT_DIR, exist_ok=True)

    done = set()
    if not a.no_resume:
        for fn in os.listdir(OUT_DIR):
            if fn.endswith(".c"):
                with open(os.path.join(OUT_DIR, fn), encoding="utf-8", errors="replace") as f:
                    for line in f:
                        if line.startswith("// ==== "):
                            done.add(line[8:].strip())

    print(f"opening {DB} ...", flush=True)
    t_open = time.time()
    rc = idapro.open_database(a.db, run_auto_analysis=False)
    print(f"open rc={rc} in {time.time()-t_open:.1f}s, "
          f"functions={ida_funcs.get_func_qty()}", flush=True)
    if rc != 0:
        sys.exit(f"failed to open database (rc={rc})")
    if not ida_hexrays.init_hexrays_plugin():
        sys.exit("Hex-Rays unavailable")

    handles = {}
    written = failed = skipped = created = 0
    failures = []

    def fail(full, rva, reason):
        failures.append({"full": full,
                         "rva": f"0x{rva:X}" if rva else None,
                         "reason": reason})

    def dump_failures():
        try:
            tmp = FAILURES + ".tmp"
            with open(tmp, "w", encoding="utf-8") as fh:
                json.dump({"count": len(failures), "failures": failures}, fh,
                          indent=1)
            os.replace(tmp, FAILURES)
        except Exception:
            pass

    t0 = time.time()
    total = len(entries)
    log = open(PROGRESS, "a", encoding="utf-8")

    def note(msg):
        line = f"[{time.strftime('%H:%M:%S')}] {msg}"
        print(line, flush=True)
        log.write(line + "\n")
        log.flush()

    note(f"start: {total} methods queued, {len(done)} already on disk")

    try:
        for i, e in enumerate(entries):
            full = e.get("full") or f"{e.get('type')}.{e.get('name')}"
            if full in done:
                skipped += 1
                continue
            rva = e.get("rva") or e.get("va")
            if not rva:
                failed += 1
                fail(full, None, "no-rva")
                continue

            # Hex-Rays only decompiles addresses that belong to a function, and
            # this database has almost none. Define it if it is missing.
            #
            # Bounds are always given explicitly. IL2CPP stubs are tail-call and
            # padding heavy, so add_func(rva) alone routinely runs past the next
            # method's start; that method then sits inside the previous function
            # and can never be defined (16 such rejects in the first 273). The
            # index is RVA-sorted, so the next entry is the exact end.
            nxt = next_rva.get(rva)
            fn = ida_funcs.get_func(rva)
            if fn is not None and fn.start_ea != rva:
                # An earlier method overran into this one -- cut it back.
                try:
                    ida_funcs.set_func_end(fn.start_ea, rva)
                except Exception:
                    pass
                fn = ida_funcs.get_func(rva)
            if fn is None or fn.start_ea != rva:
                for use_end in (True, False):
                    try:
                        if use_end and nxt:
                            ida_funcs.add_func(rva, nxt)
                        else:
                            ida_funcs.add_func(rva)
                        created += 1
                    except Exception:
                        pass
                    fn = ida_funcs.get_func(rva)
                    if fn is not None and fn.start_ea == rva:
                        break

            # Guard: decompile() happily returns the body of the ENCLOSING
            # function when the RVA is not a function start. `CriAtomPlugin.Log`
            # came back as `_start_il2cpp` that way -- a wrong body attributed to
            # the wrong method is worse than a missing one, so refuse it.
            fn = ida_funcs.get_func(rva)
            if fn is None or fn.start_ea != rva:
                failed += 1
                where = f"enclosing 0x{fn.start_ea:X}" if fn else "no function"
                fail(full, rva, "not-a-function:" + where)
                if failed <= 20:
                    note(f"SKIP {full} @0x{rva:X} ({where})")
                continue

            text = None
            err = "no-result"
            try:
                cf = ida_hexrays.decompile(rva)
                if cf is not None:
                    text = str(cf)
            except Exception as exc:  # noqa: BLE001 -- IDA raises bare Exception
                err = type(exc).__name__

            if not text:
                failed += 1
                # Why did it return nothing? A thunk flag or a tail-chunk flag
                # makes Hex-Rays skip the function outright, and both are
                # plausible here: IL2CPP is full of one-instruction stubs, and
                # add_func() over a region an earlier method overran can leave
                # the remainder marked as a tail of that method. Recording the
                # flags turns "18% failed" into a decision.
                tags = [t for t, bit in (("thunk", ida_funcs.FUNC_THUNK),
                                         ("tail", ida_funcs.FUNC_TAIL),
                                         ("lib", ida_funcs.FUNC_LIB),
                                         ("noret", ida_funcs.FUNC_NORET))
                        if fn.flags & bit]
                fail(full, rva, "no-result:" + err +
                     f":flags={'|'.join(tags) or '0'}:size={fn.end_ea - fn.start_ea}")
                if failed <= 20:
                    note(f"FAIL {full} @0x{rva:X} ({err})")
                continue

            g = safe(group_of(e))
            fh = handles.get(g)
            if fh is None:
                path = os.path.join(OUT_DIR, g + ".c")
                fresh = not os.path.exists(path) or os.path.getsize(path) == 0
                fh = open(path, "a", encoding="utf-8")
                if fresh:
                    fh.write(f"// CGSS Hex-Rays pseudo-C — group {g}\n")
                    fh.write("// generated by tools/export_hexrays.py (idalib/hexrays backend)\n\n")
                handles[g] = fh

            fh.write(f"// ==== {full}\n")
            fh.write(f"// rva 0x{rva:x} | {e.get('sig', '')}\n")
            fh.write(text.rstrip() + "\n\n")
            written += 1

            if written % 200 == 0:
                for h in handles.values():
                    h.flush()
                try:
                    ida_hexrays.clear_cached_cfuncs()
                except Exception:
                    pass
                el = time.time() - t0
                rate = written / el if el > 0 else 0
                eta = (total - i - 1) / rate / 60 if rate else 0
                note(f"{i+1}/{total} written={written} fail={failed} new_funcs={created} "
                     f"{rate:.1f}/s eta={eta:.0f}min")
                dump_failures()

            if a.limit and written >= a.limit:
                note(f"limit {a.limit} reached")
                break
    finally:
        for h in handles.values():
            try:
                h.close()
            except Exception:
                pass
        note(f"done: written={written} failed={failed} skipped={skipped} new_funcs={created}")
        dump_failures()
        log.close()
        idapro.close_database(save=a.save_db)


if __name__ == "__main__":
    main()
