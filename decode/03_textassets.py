"""03_textassets.py — export TextAsset objects (CSVs, 3d_live_data, 3d_chara_data...).

Usage: python decode/03_textassets.py 3d_live_data_season_001.unity3d 3d_chara_data.unity3d
"""
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 1
    for name in sys.argv[1:]:
        out = common.ensure_out("textassets")
        env = common.open_bundle(name)
        n = 0
        for obj in env.objects:
            if obj.type.name != "TextAsset":
                continue
            d = obj.read()
            data = common.text_asset_bytes(d)
            dst = os.path.join(out, d.m_Name if "." in d.m_Name else d.m_Name + ".csv")
            open(dst, "wb").write(data)
            head = data[:120].decode("utf-8", "replace").replace("\n", " | ")
            print(f"  {d.m_Name}: {len(data):,} B  head: {head}")
            n += 1
        print(f"{name}: {n} TextAssets -> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
