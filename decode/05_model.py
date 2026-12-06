"""05_model.py — export a rigged character model (3d_md_* bundle) to glTF 2.0
with the full bone hierarchy, skin weights, texture and optional animations
(AnimationClips from cutt/legacy motion bundles).

Output: decode/out/models/<name>.gltf + .bin (textures embedded as PNG bufferViews).
Importable into Blender / three.js / glTF viewers.

Usage:
  python decode/05_model.py 3d_md_body3108_hq.unity3d
  python decode/05_model.py 3d_md_body3108_hq.unity3d --anim 3d_cutt_an_chr_son1001_01_legacy.unity3d
"""
import io, json, os, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common
from UnityPy.helpers import MeshHelper

COMP = {"f32": 5126, "u16": 5123, "u32": 5125, "u8": 5121}


class Buf:
    def __init__(self):
        self.data = bytearray()
        self.views = []
        self.accessors = []

    def add(self, blob, align=4):
        while len(self.data) % align:
            self.data.append(0)
        off = len(self.data)
        self.data += blob
        self.views.append({"buffer": 0, "byteOffset": off, "byteLength": len(blob)})
        return len(self.views) - 1

    def accessor(self, view_idx, comp_type, count, acc_type, minmax=None):
        acc = {"bufferView": view_idx, "componentType": comp_type,
               "count": count, "type": acc_type}
        if minmax:
            acc["min"], acc["max"] = minmax
        self.accessors.append(acc)
        return len(self.accessors) - 1


def packf(vals):
    return struct.pack(f"<{len(vals)}f", *vals)


def packu(vals):
    return struct.pack(f"<{len(vals)}H", *vals)


def find_obj(env, pid, type_name):
    for ob in env.objects:
        if ob.path_id == pid and ob.type.name == type_name:
            return ob
    return None


def export(name, anim_bundles=()):
    env = common.open_bundle(name)
    smr = None
    for o in env.objects:
        if o.type.name == "SkinnedMeshRenderer":
            smr = o.read_typetree()
            break
    if smr is None:
        print("no SkinnedMeshRenderer in", name)
        return 1

    # ---- bone hierarchy (Transforms) ----
    transforms, go_names = {}, {}
    for o in env.objects:
        if o.type.name == "Transform":
            transforms[o.path_id] = o.read_typetree()
        elif o.type.name == "GameObject":
            go_names[o.path_id] = o.read_typetree().get("m_Name", "?")
    parent_of, info = {}, {}
    for pid, tt in transforms.items():
        father = tt["m_Father"]["m_PathID"]
        parent_of[pid] = father if father != 0 else None
        p, r, s = tt["m_LocalPosition"], tt["m_LocalRotation"], tt["m_LocalScale"]
        info[pid] = {"name": go_names.get(tt["m_GameObject"]["m_PathID"], f"bone_{pid}"),
                     "translation": [p["x"], p["y"], p["z"]],
                     "rotation": [r["x"], r["y"], r["z"], r["w"]],
                     "scale": [s["x"], s["y"], s["z"]]}
    path_of = {}
    for pid in info:
        chain, cur, seen = [], pid, set()
        while cur is not None and cur not in seen:
            seen.add(cur)
            if cur in info:
                chain.append(info[cur]["name"])
            cur = parent_of.get(cur)
        path_of[pid] = "/".join(reversed(chain))

    nodes, idx_of = [], {}
    for pid in [b["m_PathID"] for b in smr.get("m_Bones", [])]:
        idx_of[pid] = len(nodes)
        d = info.get(pid, {"name": f"bone_{pid}", "translation": [0, 0, 0],
                           "rotation": [0, 0, 0, 1], "scale": [1, 1, 1]})
        nodes.append({"name": d["name"], "translation": d["translation"],
                      "rotation": d["rotation"], "scale": d["scale"]})
    for pid, i in idx_of.items():
        par = parent_of.get(pid)
        if par in idx_of:
            nodes[i]["children"] = [idx_of[par]]
    name_to_node = {nd["name"]: i for i, nd in enumerate(nodes)}

    buf = Buf()

    # ---- materials + textures ----
    materials, images = [], []
    for mptr in smr.get("m_Materials", []):
        mo = find_obj(env, mptr["m_PathID"], "Material")
        if mo is None:
            continue
        mt = mo.read_typetree()
        props = mt.get("m_SavedProperties", {})
        mat = {"name": mt.get("m_Name", "mat"), "pbrMetallicRoughness": {}}
        for cname, cval in [(c[0], c[1]) if isinstance(c, tuple) else (c["first"]["m_Name"], c["second"])
                            for c in props.get("m_Colors", [])]:
            if cname == "_Color":
                mat["pbrMetallicRoughness"]["baseColorFactor"] = [cval["r"], cval["g"], cval["b"], cval["a"]]
        tex_pid = None
        for tname, tval in [(t[0], t[1]) if isinstance(t, tuple) else (t["first"]["m_Name"], t["second"])
                            for t in props.get("m_TexEnvs", [])]:
            if tname == "_MainTex":
                tex_pid = tval.get("m_Texture", {}).get("m_PathID")
        if tex_pid:
            to = find_obj(env, tex_pid, "Texture2D")
            if to is not None:
                img = to.read().image
                if img is not None:
                    b = io.BytesIO()
                    img.save(b, "PNG")
                    vi = buf.add(b.getvalue(), align=1)
                    images.append({"bufferView": vi, "mimeType": "image/png"})
                    mat["pbrMetallicRoughness"]["baseColorTexture"] = {"index": len(images) - 1}
        materials.append(mat)
    textures = [{"source": i} for i in range(len(images))]

    # ---- mesh ----
    mesh_pid = smr["m_Mesh"]["m_PathID"]
    mo = find_obj(env, mesh_pid, "Mesh")
    mh = MeshHelper.MeshHandler(mo.read(), version=(2020, 3, 8, 1))
    mh.process()
    mtt = mo.read_typetree()

    verts = mh.m_Vertices
    fverts = [x for t in verts for x in t[:3]]
    acc_pos = buf.accessor(buf.add(packf(fverts)), COMP["f32"], len(fverts) // 3, "VEC3",
                           ([min(fverts[0::3]), min(fverts[1::3]), min(fverts[2::3])],
                            [max(fverts[0::3]), max(fverts[1::3]), max(fverts[2::3])]))
    acc_nrm = None
    if mh.m_Normals:
        fn = [x for t in mh.m_Normals for x in t[:3]]
        acc_nrm = buf.accessor(buf.add(packf(fn)), COMP["f32"], len(fn) // 3, "VEC3")
    acc_uv = None
    if mh.m_UV0:
        fu = [x for t in mh.m_UV0 for x in t[:2]]
        acc_uv = buf.accessor(buf.add(packf(fu)), COMP["f32"], len(fu) // 2, "VEC2")
    fjoint, fweight = [], []
    for j in mh.m_BoneIndices:
        t = list(j)[:4]
        fjoint.extend(t + [0] * (4 - len(t)))
    for w in mh.m_BoneWeights:
        t = list(w)[:4]
        fweight.extend(t + [0.0] * (4 - len(t)))
    acc_jnt = buf.accessor(buf.add(packu(fjoint)), COMP["u16"], len(fjoint) // 4, "VEC4")
    acc_wgt = buf.accessor(buf.add(packf(fweight)), COMP["f32"], len(fweight) // 4, "VEC4")

    comp_idx = COMP["u16"] if len(verts) < 65536 else COMP["u32"]
    pack_idx = packu if comp_idx == COMP["u16"] else (
        lambda v: struct.pack(f"<{len(v)}I", *v))
    primitives = []
    for sm_i, tris in enumerate(mh.get_triangles()):
        idx = [i for t in tris for i in t]
        if not idx:
            continue
        ai = buf.accessor(buf.add(pack_idx(idx)), comp_idx, len(idx), "SCALAR")
        pr = {"attributes": {"POSITION": acc_pos}, "indices": ai, "mode": 4}
        if acc_nrm:
            pr["attributes"]["NORMAL"] = acc_nrm
        if acc_uv:
            pr["attributes"]["TEXCOORD_0"] = acc_uv
        pr["attributes"]["JOINTS_0"] = acc_jnt
        pr["attributes"]["WEIGHTS_0"] = acc_wgt
        if sm_i < len(materials):
            pr["material"] = sm_i
        primitives.append(pr)
    mesh = {"primitives": primitives}

    ibm = []
    for m in (mtt.get("m_BindPose") or []):
        for row in range(4):
            for col in range(4):
                ibm.append(m[f"e{row}{col}"])
    acc_ibm = buf.accessor(buf.add(packf(ibm)), COMP["f32"], len(ibm) // 16, "MAT4")
    skin = {"joints": list(range(len(nodes))), "inverseBindMatrices": acc_ibm}

    # ---- animations ----
    animations = []
    for ab in anim_bundles:
        aenv = common.open_bundle(common.fetch(ab, quiet=True))
        for o in aenv.objects:
            if o.type.name != "AnimationClip":
                continue
            tt = o.read_typetree()
            samplers, channels = [], []
            for kind, key, comps, vec in (("rotation", "m_RotationCurves", 4, "VEC4"),
                                          ("position", "m_PositionCurves", 3, "VEC3"),
                                          ("scale", "m_ScaleCurves", 3, "VEC3")):
                for c in tt.get(key, []):
                    keys = c.get("curve", {}).get("m_Curve", [])
                    if not keys:
                        continue
                    ni = name_to_node.get(c.get("path", "").split("/")[-1])
                    if ni is None:
                        continue
                    times = [k["time"] for k in keys]
                    vals = []
                    for k in keys:
                        v = k["value"]
                        if kind == "rotation":
                            vals.extend([v["x"], v["y"], v["z"], v["w"]])
                        else:
                            vals.extend([v["x"], v["y"], v["z"]])
                    ti = buf.accessor(buf.add(packf(times)), COMP["f32"], len(times), "SCALAR",
                                      ([min(times)], [max(times)]))
                    vi = buf.accessor(buf.add(packf(vals)), COMP["f32"], len(vals) // comps, vec)
                    samplers.append({"input": ti, "output": vi, "interpolation": "LINEAR"})
                    channels.append({"sampler": len(samplers) - 1,
                                     "target": {"node": ni, "path": kind}})
            if channels:
                animations.append({"name": tt.get("m_Name", "clip"),
                                   "samplers": samplers, "channels": channels})
        pass

    gltf = {
        "asset": {"version": "2.0", "generator": "idolMaster decode/05_model.py"},
        "scene": 0, "scenes": [{"nodes": [0]}],
        "nodes": nodes,
        "skins": [skin],
        "meshes": [mesh],
        "materials": materials,
        "images": images,
        "textures": textures,
        "animations": animations,
        "buffers": [{"byteLength": len(buf.data)}],
        "bufferViews": buf.views,
        "accessors": buf.accessors,
    }
    out = common.ensure_out("models")
    stem = os.path.splitext(os.path.basename(name))[0]
    open(os.path.join(out, stem + ".bin"), "wb").write(buf.data)
    gltf["buffers"][0]["uri"] = stem + ".bin"
    gpath = os.path.join(out, stem + ".gltf")
    with open(gpath, "w", encoding="utf-8") as f:
        json.dump(gltf, f)
    print(f"{name}: {len(nodes)} bones, {len(verts)} verts, "
          f"{len(primitives)} primitives, {len(animations)} animations -> {gpath}")
    return 0


def main():
    args = sys.argv[1:]
    anims = []
    if "--anim" in args:
        i = args.index("--anim")
        anims = args[i + 1:]
        args = args[:i]
    if not args:
        print(__doc__)
        return 1
    return export(args[0], anim_bundles=anims)


if __name__ == "__main__":
    sys.exit(main())
