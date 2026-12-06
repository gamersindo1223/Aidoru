"""04_shaders.py — dump Shader objects (name, properties via m_ParsedForm, baked text).

Usage: python decode/04_shaders.py 3d_shader01.unity3d 3d_md_body3108_hq.unity3d
"""
import os, sys, json
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 1
    for name in sys.argv[1:]:
        out = common.ensure_out("shaders")
        env = common.open_bundle(name)
        n = 0
        for obj in env.objects:
            if obj.type.name != "Shader":
                continue
            tt = obj.read_typetree()
            info = {"name": tt.get("m_Name") or tt.get("m_ParsedForm", {}).get("m_Name", ""),
                    "props": [], "subshaders": len(tt.get("m_ParsedForm", {}).get("m_SubShaders", []))}
            form = tt.get("m_ParsedForm") or {}
            for p in form.get("m_Props", {}).get("m_Props", []):
                info["props"].append({
                    "name": p.get("m_Name"),
                    "type": p.get("m_Type"),
                    "def": (p.get("m_Def") or {}).get("x"),
                    "texture_dim": p.get("m_TexDim"),
                })
            safe = (info["name"] or f"shader_{obj.path_id}").replace("/", "_")
            dst = os.path.join(out, safe + ".json")
            with open(dst, "w", encoding="utf-8") as f:
                json.dump(info, f, indent=1)
            print(f"  {info['name']}: {len(info['props'])} props, {info['subshaders']} subshaders -> {os.path.basename(dst)}")
            n += 1
        print(f"{name}: {n} shaders -> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
