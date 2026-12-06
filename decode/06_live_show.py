"""06_live_show.py — assemble a 3D live show from its music_id.

Reads 3d_live_data CSV (per-song rows: cutt/bg/camera/chara_motion/uvmovies...),
maps each column to its Unity bundle name, resolves every bundle in the CDN cache
(--fetch downloads missing ones) and lists chara model bundles for the idols.

Usage:
  python decode/06_live_show.py 1001
  python decode/06_live_show.py 1001 --fetch
"""
import csv, io, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common

# column value -> candidate bundle-name builders (tried in order)
BUILDERS = {
    "camera":       ["3d_cutt_ac_{v}.unity3d"],
    "chara_motion": ["3d_cutt_{v}.unity3d"],
    "bg":           ["3d_stage_{v}_hq.unity3d", "3d_stage_{v}.unity3d"],
    "cutt":         ["3d_cutt_{v}.unity3d"],
    "post_effect":  ["3d_posteffect_{v}.unity3d", "3d_props_{v}.unity3d"],
    "live_light_cap": ["3d_cyalume_3d_{v}.unity3d", "3d_cyalume_m{v}.unity3d"],
    "live_bottom_m": ["3d_cyalume_m{v}.unity3d"],
    "live_bottom_s": ["3d_cyalume_m{v}.unity3d"],
}
UVM = ["uvmovie%02d" % i for i in range(8)]


def load_live_csv():
    import UnityPy
    names = ["3d_live.unity3d"] + common.find_names("3d_live_data%", 50)
    rows = []
    for nm in names:
        try:
            env = common.open_bundle(common.fetch(nm, quiet=True))
        except Exception as e:
            print("  (skip", nm, type(e).__name__, ")")
            continue
        for o in env.objects:
            if o.type.name == "TextAsset":
                data = common.text_asset_bytes(o.read())
                for row in csv.DictReader(io.StringIO(data.decode("utf-8", "replace"))):
                    row["_src"] = nm
                    rows.append(row)
    return rows


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 1
    music_id = sys.argv[1].strip()
    fetch = "--fetch" in sys.argv
    rows = load_live_csv()
    show = [r for r in rows if r.get("debug_music_data_id") == music_id or r.get("id") == music_id]
    if not show:
        print(f"no 3d_live_data row for music_id {music_id}")
        print("known ids sample:", sorted({r.get('debug_music_data_id') for r in rows})[:15])
        return 1
    for r in show:
        print(f"=== show id={r['id']} (music {r.get('debug_music_data_id')}) from {r['_src']}")
        for col in ("cutt", "bg", "camera", "chara_motion", "post_effect",
                    "live_light_cap", "live_bottom_m", "live_bottom_s") + tuple(UVM):
            v = (r.get(col) or "").strip()
            if not v:
                continue
            cands = BUILDERS.get(col, ["3d_{v}.unity3d"]) + \
                    ([f"3d_uvm_{v}.unity3d"] if col in UVM else [])
            found = None
            for tpl in cands:
                bn = tpl.format(v=v)
                p = common.resolve(bn)
                if p:
                    found = bn
                    break
            if not found and fetch:
                for tpl in cands:
                    bn = tpl.format(v=v)
                    try:
                        common.fetch(bn, quiet=True)
                        found = bn
                        break
                    except Exception:
                        continue
            if not found:
                # fallback: search manifest for any asset containing the value, resolve it
                cands2 = common.find_names("%" + v + "%", 5)
                resolved = []
                for cn in cands2:
                    try:
                        common.fetch(cn, quiet=True)
                        resolved.append(cn)
                    except Exception:
                        pass
                found = resolved[0] if resolved else (
                    "manifest: " + ", ".join(cands2[:3]) if cands2 else "NOT FOUND in manifest")
            status = found
            print(f"  {col:16s} {v:34s} -> {status}")
        # chara models hinted by the motion name (an_chr_<group><id>_NN)
        mot = r.get("chara_motion", "")
        if "chr_" in mot:
            gid = mot.split("chr_")[1].split("_")[0]
            digits = "".join(ch for ch in gid if ch.isdigit())
            if digits:
                print(f"  chara models for {gid}: "
                      f"search 3d_md_*{digits}* (body/face/hair via 3d_md_body{digits}, "
                      f"3d_md_face{digits}*, 3d_md_hair{digits}*)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
