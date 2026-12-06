"""02_textures.py — export Texture2D / Sprite objects from bundle(s) as PNG.

Usage: python decode/02_textures.py 3d_md_body3108_hq.unity3d 3d_stage_1001_hq.unity3d
"""
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 1
    for name in sys.argv[1:]:
        out = common.ensure_out("textures/" + os.path.splitext(os.path.basename(name))[0])
        env = common.open_bundle(name)
        n = 0
        for obj in env.objects:
            if obj.type.name not in ("Texture2D", "Sprite"):
                continue
            d = obj.read()
            fn = getattr(d, "m_Name", "") or f"{obj.type.name}_{obj.path_id}"
            img = getattr(d, "image", None)
            if img is None:
                continue
            dst = os.path.join(out, fn + ".png")
            img.save(dst)
            n += 1
            print(f"  {obj.type.name}: {fn} {img.size}")
        print(f"{name}: {n} images -> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
