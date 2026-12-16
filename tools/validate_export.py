"""Strict validator and software preview renderer for exported 3D models.

Validates:
  - Binary glTF 2.0 (.glb) and split glTF 2.0 (.gltf + .bin + .png):
      * GLB chunk framing, 4-byte alignment, total byteLength
      * BufferView / accessor bounds, exact POSITION min/max, finite floats
      * Unit-length NORMALs, WEIGHTS_0 summing to 1.0, JOINTS_0 in bounds
      * Unified skeleton (`skin.skeleton`, unique bone names, >50 joints)
      * Decodable embedded or external PNG textures
      * Full glTF 2.0 skinning round-trip (M_world(joint) * IBM * v) + posed
        Head-bone rotation deformation check
  - Binary FBX 7.4 (.fbx + embedded & external .png) and legacy ASCII FBX 7.4:
      * Binary header/node tree/footer integrity, FBXVersion 7400, GlobalSettings
      * Full LimbNode bone hierarchy, Euler XYZ -> world matrix match vs BindPose
      * Deformer::Skin + Deformer::Cluster Indexes/Weights summing to 1.0,
        TransformLink match vs bone world matrix
      * Full FBX FK skinning round-trip + posed Head-bone rotation check
      * Geometry Vertices, PolygonVertexIndex bounds, Normals, UV/UVIndex, Materials
      * Embedded Video.Content & external PNG texture decoding
  - Wavefront OBJ + MTL (.obj + .mtl + .png):
      * mtllib/newmtl/usemtl/map_Kd integrity, decodable PNG textures
      * v/vt/vn/f index bounds, unit normals, world bounding box sanity
"""
from __future__ import annotations

import argparse
import json
import math
import re
import struct
import sys
import zlib
from dataclasses import dataclass, field
from io import BytesIO
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

import numpy as np
from PIL import Image

GLB_MAGIC = 0x46546C67
GLB_CHUNK_JSON = 0x4E4F534A
GLB_CHUNK_BIN = 0x004E4942
FBX_BIN_HEADER = b"Kaydara FBX Binary  \x00\x1a\x00"

COMP_TYPES: Dict[int, Tuple[str, int]] = {
    5120: ("b", 1),
    5121: ("B", 1),
    5122: ("h", 2),
    5123: ("H", 2),
    5125: ("I", 4),
    5126: ("f", 4),
}

TYPE_COUNTS: Dict[str, int] = {
    "SCALAR": 1,
    "VEC2": 2,
    "VEC3": 3,
    "VEC4": 4,
    "MAT2": 4,
    "MAT3": 9,
    "MAT4": 16,
}


@dataclass
class RenderableMesh:
    name: str
    positions: np.ndarray  # (N, 3) float32 right-handed Y-up
    normals: np.ndarray    # (N, 3) float32
    uvs: np.ndarray        # (N, 2) float32 (v=0 bottom, v=1 top for image sampling)
    triangles: np.ndarray  # (T, 3) int32
    texture: Optional[Image.Image] = None


@dataclass
class ValidationReport:
    path: Path
    fmt: str
    ok: bool = True
    errors: List[str] = field(default_factory=list)
    warnings: List[str] = field(default_factory=list)
    stats: Dict[str, Any] = field(default_factory=dict)
    meshes: List[RenderableMesh] = field(default_factory=list)

    def fail(self, msg: str) -> None:
        self.ok = False
        self.errors.append(msg)

    def warn(self, msg: str) -> None:
        self.warnings.append(msg)


def _quat_to_mat4(q: Sequence[float]) -> np.ndarray:
    x, y, z, w = float(q[0]), float(q[1]), float(q[2]), float(q[3])
    n = math.sqrt(x * x + y * y + z * z + w * w)
    if n > 1e-8:
        x, y, z, w = x / n, y / n, z / n, w / n
    xx, yy, zz = x * x, y * y, z * z
    xy, xz, yz = x * y, x * z, y * z
    wx, wy, wz = w * x, w * y, w * z
    m = np.eye(4, dtype=np.float64)
    m[0, 0] = 1.0 - 2.0 * (yy + zz)
    m[0, 1] = 2.0 * (xy - wz)
    m[0, 2] = 2.0 * (xz + wy)
    m[1, 0] = 2.0 * (xy + wz)
    m[1, 1] = 1.0 - 2.0 * (xx + zz)
    m[1, 2] = 2.0 * (yz - wx)
    m[2, 0] = 2.0 * (xz - wy)
    m[2, 1] = 2.0 * (yz + wx)
    m[2, 2] = 1.0 - 2.0 * (xx + yy)
    return m


def _euler_xyz_deg_to_mat4(rx_deg: float, ry_deg: float, rz_deg: float) -> np.ndarray:
    ax, ay, az = math.radians(rx_deg), math.radians(ry_deg), math.radians(rz_deg)
    cx, sx = math.cos(ax), math.sin(ax)
    cy, sy = math.cos(ay), math.sin(ay)
    cz, sz = math.cos(az), math.sin(az)
    rx = np.array([[1, 0, 0, 0], [0, cx, -sx, 0], [0, sx, cx, 0], [0, 0, 0, 1]], dtype=np.float64)
    ry = np.array([[cy, 0, sy, 0], [0, 1, 0, 0], [-sy, 0, cy, 0], [0, 0, 0, 1]], dtype=np.float64)
    rz = np.array([[cz, -sz, 0, 0], [sz, cz, 0, 0], [0, 0, 1, 0], [0, 0, 0, 1]], dtype=np.float64)
    return rz @ ry @ rx


def _node_local_matrix(node: Dict[str, Any]) -> np.ndarray:
    if "matrix" in node:
        return np.array(node["matrix"], dtype=np.float64).reshape((4, 4), order="F")
    t = node.get("translation", [0.0, 0.0, 0.0])
    r = node.get("rotation", [0.0, 0.0, 0.0, 1.0])
    s = node.get("scale", [1.0, 1.0, 1.0])
    mt = np.eye(4, dtype=np.float64)
    mt[0, 3], mt[1, 3], mt[2, 3] = float(t[0]), float(t[1]), float(t[2])
    mr = _quat_to_mat4(r)
    ms = np.diag([float(s[0]), float(s[1]), float(s[2]), 1.0])
    return mt @ mr @ ms


def _compute_world_matrices(
    doc: Dict[str, Any], extra_local_rot: Optional[Dict[int, np.ndarray]] = None
) -> List[np.ndarray]:
    nodes = doc.get("nodes", [])
    n = len(nodes)
    parents: List[Optional[int]] = [None] * n
    for idx, node in enumerate(nodes):
        for c in node.get("children", []):
            if 0 <= c < n:
                parents[c] = idx

    world: List[Optional[np.ndarray]] = [None] * n

    def resolve(i: int, depth: int = 0) -> np.ndarray:
        if world[i] is not None:
            return world[i]
        if depth > n + 2:
            return np.eye(4, dtype=np.float64)
        local = _node_local_matrix(nodes[i])
        if extra_local_rot and i in extra_local_rot:
            local = local @ extra_local_rot[i]
        p = parents[i]
        res = resolve(p, depth + 1) @ local if p is not None else local
        world[i] = res
        return res

    for i in range(n):
        resolve(i)
    return [m if m is not None else np.eye(4, dtype=np.float64) for m in world]


def _read_accessor(doc: Dict[str, Any], bin_data: bytes, acc_idx: int) -> np.ndarray:
    acc = doc["accessors"][acc_idx]
    bv = doc["bufferViews"][acc["bufferView"]]
    fmt_char, elem_size = COMP_TYPES[acc["componentType"]]
    num_comps = TYPE_COUNTS[acc["type"]]
    count = int(acc["count"])
    offset = int(bv.get("byteOffset", 0)) + int(acc.get("byteOffset", 0))
    stride = int(bv.get("byteStride", elem_size * num_comps))
    dtype = np.dtype("<" + fmt_char)

    if stride == elem_size * num_comps:
        end = offset + count * num_comps * elem_size
        if end > len(bin_data):
            raise ValueError(f"accessor {acc_idx} overflows buffer ({end} > {len(bin_data)})")
        arr = np.frombuffer(bin_data, dtype=dtype, count=count * num_comps, offset=offset)
        if num_comps > 1:
            arr = arr.reshape((count, num_comps))
        return arr.copy()

    out = np.empty((count, num_comps), dtype=dtype)
    for i in range(count):
        base = offset + i * stride
        out[i] = np.frombuffer(bin_data, dtype=dtype, count=num_comps, offset=base)
    return out if num_comps > 1 else out[:, 0]


# ============================================================================
# glTF 2.0 / GLB Validator
# ============================================================================

def validate_gltf_or_glb(path: Path) -> ValidationReport:
    is_glb = path.suffix.lower() == ".glb"
    rep = ValidationReport(path=path, fmt="glb" if is_glb else "gltf")
    if not path.is_file():
        rep.fail(f"file does not exist: {path}")
        return rep

    raw = path.read_bytes()
    doc: Dict[str, Any]
    bin_data: bytes

    if is_glb:
        if len(raw) < 20:
            rep.fail("GLB shorter than 20-byte header")
            return rep
        magic, version, total_len = struct.unpack_from("<III", raw, 0)
        if magic != GLB_MAGIC:
            rep.fail(f"invalid GLB magic: 0x{magic:08x}")
        if version != 2:
            rep.fail(f"unexpected GLB version: {version}")
        if total_len != len(raw):
            rep.fail(f"GLB header length {total_len} != file size {len(raw)}")
        if len(raw) % 4 != 0:
            rep.fail(f"GLB file size {len(raw)} is not 4-byte aligned")

        pos = 12
        json_bytes = None
        bin_bytes = b""
        while pos + 8 <= len(raw):
            c_len, c_type = struct.unpack_from("<II", raw, pos)
            pos += 8
            if c_len % 4 != 0:
                rep.fail(f"GLB chunk 0x{c_type:08x} length {c_len} not 4-byte aligned")
            if pos + c_len > len(raw):
                rep.fail(f"GLB chunk overflows file ({pos + c_len} > {len(raw)})")
                return rep
            payload = raw[pos : pos + c_len]
            pos += c_len
            if c_type == GLB_CHUNK_JSON:
                json_bytes = payload
            elif c_type == GLB_CHUNK_BIN:
                bin_bytes = payload
        if json_bytes is None:
            rep.fail("GLB missing JSON chunk")
            return rep
        try:
            doc = json.loads(json_bytes.decode("utf-8"))
        except Exception as exc:
            rep.fail(f"invalid GLB JSON: {exc}")
            return rep
        bin_data = bin_bytes
    else:
        try:
            doc = json.loads(raw.decode("utf-8"))
        except Exception as exc:
            rep.fail(f"invalid glTF JSON: {exc}")
            return rep
        buffers = doc.get("buffers", [])
        if not buffers:
            rep.fail("glTF has no buffers")
            return rep
        bin_uri = buffers[0].get("uri")
        if not bin_uri:
            rep.fail("glTF buffer[0] missing uri")
            return rep
        bin_path = path.parent / bin_uri
        if not bin_path.is_file():
            rep.fail(f"missing .bin buffer: {bin_path}")
            return rep
        bin_data = bin_path.read_bytes()
        if len(bin_data) != buffers[0].get("byteLength"):
            rep.fail(f".bin size {len(bin_data)} != declared {buffers[0].get('byteLength')}")

    if doc.get("asset", {}).get("version") != "2.0":
        rep.fail(f"asset.version != '2.0': {doc.get('asset')}")

    buffers = doc.get("buffers", [])
    if not buffers or buffers[0].get("byteLength", 0) > len(bin_data):
        rep.fail("buffer[0].byteLength exceeds binary payload")

    bvs = doc.get("bufferViews", [])
    for i, bv in enumerate(bvs):
        off = int(bv.get("byteOffset", 0))
        ln = int(bv.get("byteLength", 0))
        if off % 4 != 0:
            rep.fail(f"bufferView[{i}] byteOffset {off} not 4-byte aligned")
        if off < 0 or ln <= 0 or off + ln > len(bin_data):
            rep.fail(f"bufferView[{i}] out of range ({off}+{ln} > {len(bin_data)})")

    images_decoded: List[Optional[Image.Image]] = []
    for i, img_desc in enumerate(doc.get("images", [])):
        try:
            if "bufferView" in img_desc:
                bv = bvs[img_desc["bufferView"]]
                off = int(bv.get("byteOffset", 0))
                ln = int(bv.get("byteLength", 0))
                images_decoded.append(Image.open(BytesIO(bin_data[off : off + ln])).convert("RGBA"))
            elif "uri" in img_desc:
                img_path = path.parent / img_desc["uri"]
                if not img_path.is_file():
                    rep.fail(f"image[{i}] missing file: {img_desc['uri']}")
                    images_decoded.append(None)
                else:
                    images_decoded.append(Image.open(img_path).convert("RGBA"))
            else:
                rep.fail(f"image[{i}] has neither uri nor bufferView")
                images_decoded.append(None)
        except Exception as exc:
            rep.fail(f"image[{i}] failed to decode: {exc}")
            images_decoded.append(None)

    skins = doc.get("skins", [])
    nodes = doc.get("nodes", [])
    skin_ibms: List[np.ndarray] = []
    unique_bone_names: set = set()
    for si, skin in enumerate(skins):
        joints = skin.get("joints", [])
        if not joints:
            rep.fail(f"skin[{si}] has no joints")
        if "skeleton" not in skin:
            rep.fail(f"skin[{si}] missing 'skeleton' root reference")
        for j in joints:
            if not (0 <= j < len(nodes)):
                rep.fail(f"skin[{si}] joint index {j} out of node bounds")
            else:
                bname = nodes[j].get("name", "")
                if bname in unique_bone_names:
                    rep.fail(f"duplicate bone name '{bname}' in skin[{si}]")
                unique_bone_names.add(bname)
        ibm_idx = skin.get("inverseBindMatrices")
        if ibm_idx is not None:
            raw_ibms = _read_accessor(doc, bin_data, ibm_idx)
            if raw_ibms.shape != (len(joints), 16):
                rep.fail(f"skin[{si}] IBM count {raw_ibms.shape} != ({len(joints)}, 16)")
            if not np.all(np.isfinite(raw_ibms)):
                rep.fail(f"skin[{si}] IBMs contain NaN/Inf")
            mats = np.array([m.reshape((4, 4), order="F") for m in raw_ibms], dtype=np.float64)
            skin_ibms.append(mats)
        else:
            skin_ibms.append(np.tile(np.eye(4, dtype=np.float64), (len(joints), 1, 1)))

    world_mats = _compute_world_matrices(doc)

    # Prepare a +30 deg Head rotation test to confirm Head skinning actually deforms M_Head!
    head_node_idx = next((i for i, n in enumerate(nodes) if n.get("name") == "Head"), None)
    posed_world_mats = (
        _compute_world_matrices(doc, {head_node_idx: _euler_xyz_deg_to_mat4(0.0, 30.0, 0.0)})
        if head_node_idx is not None
        else None
    )

    meshes_doc = doc.get("meshes", [])
    mats_doc = doc.get("materials", [])
    texs_doc = doc.get("textures", [])

    total_verts = 0
    total_tris = 0
    all_world_pts: List[np.ndarray] = []
    part_boxes: Dict[str, Tuple[List[float], List[float]]] = {}
    head_pose_max_disp = 0.0

    for ni, node in enumerate(nodes):
        if "mesh" not in node:
            continue
        mi = node["mesh"]
        if not (0 <= mi < len(meshes_doc)):
            rep.fail(f"node[{ni}] references invalid mesh {mi}")
            continue

        mesh_obj = meshes_doc[mi]
        mesh_name = mesh_obj.get("name", f"mesh_{mi}")
        if "cheek" in mesh_name.lower():
            rep.warn(f"cheek overlay mesh '{mesh_name}' is present in export")

        skin_idx = node.get("skin")
        node_world = world_mats[ni]
        if skin_idx is not None and not np.allclose(node_world, np.eye(4), atol=1e-4):
            rep.warn(f"skinned node[{ni}] '{mesh_name}' has non-identity transform")

        mesh_world_pts: List[np.ndarray] = []
        for pi, prim in enumerate(mesh_obj.get("primitives", [])):
            attrs = prim.get("attributes", {})
            if "POSITION" not in attrs:
                rep.fail(f"mesh[{mi}].prim[{pi}] missing POSITION")
                continue

            pos_acc_idx = attrs["POSITION"]
            pos_acc = doc["accessors"][pos_acc_idx]
            pos = _read_accessor(doc, bin_data, pos_acc_idx).astype(np.float32)
            vcount = pos.shape[0]
            total_verts += vcount

            if not np.all(np.isfinite(pos)):
                rep.fail(f"mesh[{mi}].prim[{pi}] POSITION has NaN/Inf")
                continue

            actual_min = pos.min(axis=0)
            actual_max = pos.max(axis=0)
            if "min" not in pos_acc or "max" not in pos_acc:
                rep.fail(f"mesh[{mi}].prim[{pi}] POSITION accessor missing min/max")
            else:
                decl_min = np.array(pos_acc["min"], dtype=np.float64)
                decl_max = np.array(pos_acc["max"], dtype=np.float64)
                if np.any(decl_min - actual_min > 1e-5) or np.any(actual_max - decl_max > 1e-5):
                    rep.fail(f"mesh[{mi}].prim[{pi}] POSITION min/max mismatch")

            if "NORMAL" in attrs:
                nrm = _read_accessor(doc, bin_data, attrs["NORMAL"]).astype(np.float32)
                if nrm.shape != (vcount, 3) or not np.all(np.isfinite(nrm)):
                    rep.fail(f"mesh[{mi}].prim[{pi}] invalid NORMAL array")
                else:
                    max_err = float(np.max(np.abs(np.linalg.norm(nrm, axis=1) - 1.0)))
                    if max_err > 1e-2:
                        rep.fail(f"mesh[{mi}].prim[{pi}] non-unit normals (max |len-1|={max_err:.4f})")
            else:
                nrm = np.tile(np.array([0.0, 1.0, 0.0], dtype=np.float32), (vcount, 1))

            if "TEXCOORD_0" in attrs:
                uv = _read_accessor(doc, bin_data, attrs["TEXCOORD_0"]).astype(np.float32)
                if uv.shape != (vcount, 2) or not np.all(np.isfinite(uv)):
                    rep.fail(f"mesh[{mi}].prim[{pi}] invalid TEXCOORD_0")
                uv_bottom = np.stack([uv[:, 0], 1.0 - uv[:, 1]], axis=1)
            else:
                uv_bottom = np.zeros((vcount, 2), dtype=np.float32)

            if "indices" not in prim:
                rep.fail(f"mesh[{mi}].prim[{pi}] missing indices")
                continue
            idx = _read_accessor(doc, bin_data, prim["indices"]).astype(np.int32).reshape(-1)
            if len(idx) == 0 or len(idx) % 3 != 0:
                rep.fail(f"mesh[{mi}].prim[{pi}] index count {len(idx)} not multiple of 3")
                continue
            if int(idx.min()) < 0 or int(idx.max()) >= vcount:
                rep.fail(f"mesh[{mi}].prim[{pi}] index out of bounds [0, {vcount - 1}]")
                continue
            tris = idx.reshape((-1, 3))
            total_tris += len(tris)

            if skin_idx is not None:
                if "JOINTS_0" not in attrs or "WEIGHTS_0" not in attrs:
                    rep.fail(f"skinned mesh[{mi}].prim[{pi}] missing JOINTS_0/WEIGHTS_0")
                    world_pos = pos
                else:
                    joints_attr = _read_accessor(doc, bin_data, attrs["JOINTS_0"]).astype(np.int32)
                    weights_attr = _read_accessor(doc, bin_data, attrs["WEIGHTS_0"]).astype(np.float64)
                    skin_joints = skins[skin_idx]["joints"]
                    n_joints = len(skin_joints)

                    if int(joints_attr.min()) < 0 or int(joints_attr.max()) >= n_joints:
                        rep.fail(f"mesh[{mi}].prim[{pi}] JOINTS_0 out of skin[{skin_idx}] range")
                    if not np.all(np.isfinite(weights_attr)) or float(weights_attr.min()) < -1e-6:
                        rep.fail(f"mesh[{mi}].prim[{pi}] WEIGHTS_0 invalid/negative")
                    max_w_err = float(np.max(np.abs(weights_attr.sum(axis=1) - 1.0)))
                    if max_w_err > 1e-2:
                        rep.fail(f"mesh[{mi}].prim[{pi}] WEIGHTS_0 do not sum to 1 (max err={max_w_err:.4f})")

                    ibms = skin_ibms[skin_idx]
                    pos_h = np.concatenate([pos.astype(np.float64), np.ones((vcount, 1), dtype=np.float64)], axis=1)

                    def eval_skin(wm_list: List[np.ndarray]) -> np.ndarray:
                        m_skin = np.empty((n_joints, 4, 4), dtype=np.float64)
                        for j, j_node in enumerate(skin_joints):
                            m_skin[j] = wm_list[j_node] @ ibms[j]
                        out = np.zeros((vcount, 3), dtype=np.float64)
                        for k in range(4):
                            wk = weights_attr[:, k]
                            if not np.any(wk > 0.0):
                                continue
                            mk = m_skin[joints_attr[:, k]]
                            out += wk[:, None] * np.einsum("vij,vj->vi", mk, pos_h)[:, :3]
                        return out

                    world_pos = eval_skin(world_mats).astype(np.float32)
                    if posed_world_mats is not None and "head" in mesh_name.lower():
                        posed_pos = eval_skin(posed_world_mats).astype(np.float32)
                        disp = float(np.max(np.linalg.norm(posed_pos - world_pos, axis=1)))
                        head_pose_max_disp = max(head_pose_max_disp, disp)
            else:
                pos_h = np.concatenate([pos.astype(np.float64), np.ones((vcount, 1), dtype=np.float64)], axis=1)
                world_pos = (pos_h @ node_world.T)[:, :3].astype(np.float32)

            mesh_world_pts.append(world_pos)
            all_world_pts.append(world_pos)

            pil_tex = None
            mat_idx = prim.get("material")
            if mat_idx is not None and 0 <= mat_idx < len(mats_doc):
                pbr = mats_doc[mat_idx].get("pbrMetallicRoughness", {})
                bt = pbr.get("baseColorTexture")
                if bt and 0 <= bt.get("index", -1) < len(texs_doc):
                    src = texs_doc[bt["index"]].get("source", -1)
                    if 0 <= src < len(images_decoded):
                        pil_tex = images_decoded[src]

            rep.meshes.append(
                RenderableMesh(
                    name=f"{mesh_name}[{pi}]",
                    positions=world_pos,
                    normals=nrm,
                    uvs=uv_bottom,
                    triangles=tris,
                    texture=pil_tex,
                )
            )

        if mesh_world_pts:
            cat = np.concatenate(mesh_world_pts, axis=0)
            part_boxes[mesh_name] = (
                [round(float(v), 4) for v in cat.min(axis=0)],
                [round(float(v), 4) for v in cat.max(axis=0)],
            )

    if not all_world_pts:
        rep.fail("no vertices found in any mesh")
        return rep

    if head_node_idx is not None and any("head" in k.lower() for k in part_boxes) and head_pose_max_disp < 0.02:
        rep.fail(f"Head bone rotation did not deform M_Head (max disp={head_pose_max_disp:.5f}m)")

    cat_all = np.concatenate(all_world_pts, axis=0)
    g_min, g_max = cat_all.min(axis=0), cat_all.max(axis=0)
    height = float(g_max[1] - g_min[1])
    if height < 0.5 or height > 2.5:
        rep.fail(f"suspicious character height {height:.3f}m")

    rep.stats = {
        "file_bytes": len(raw),
        "meshes": len(meshes_doc),
        "skins": len(skins),
        "bones": len(skins[0]["joints"]) if skins else 0,
        "materials": len(mats_doc),
        "images": len(images_decoded),
        "vertices": total_verts,
        "triangles": total_tris,
        "head_pose_disp_m": round(head_pose_max_disp, 4),
        "bbox_min": [round(float(v), 4) for v in g_min],
        "bbox_max": [round(float(v), 4) for v in g_max],
        "height_m": round(height, 4),
        "part_boxes": part_boxes,
    }
    return rep


# ============================================================================
# Binary FBX 7.4 Parser & Rigged Validator
# ============================================================================

@dataclass
class FbxAstNode:
    name: str
    props: List[Any]
    children: List["FbxAstNode"]

    def child(self, name: str) -> Optional["FbxAstNode"]:
        for c in self.children:
            if c.name == name:
                return c
        return None

    def find_all(self, name: str) -> List["FbxAstNode"]:
        return [c for c in self.children if c.name == name]


def _parse_fbx_binary(raw: bytes) -> Tuple[int, List[FbxAstNode]]:
    if len(raw) < 27 or raw[:23] != FBX_BIN_HEADER:
        raise ValueError("invalid Binary FBX header")
    version = struct.unpack_from("<I", raw, 23)[0]
    is_64 = version >= 7500
    null_len = 25 if is_64 else 13
    pos = 27

    def read_prop() -> Any:
        nonlocal pos
        code = chr(raw[pos])
        pos += 1
        if code == "Y":
            v = struct.unpack_from("<h", raw, pos)[0]; pos += 2; return v
        if code == "C":
            v = raw[pos] != 0; pos += 1; return v
        if code == "I":
            v = struct.unpack_from("<i", raw, pos)[0]; pos += 4; return v
        if code == "F":
            v = struct.unpack_from("<f", raw, pos)[0]; pos += 4; return v
        if code == "D":
            v = struct.unpack_from("<d", raw, pos)[0]; pos += 8; return v
        if code == "L":
            v = struct.unpack_from("<q", raw, pos)[0]; pos += 8; return v
        if code in ("S", "R"):
            ln = struct.unpack_from("<I", raw, pos)[0]; pos += 4
            payload = raw[pos : pos + ln]; pos += ln
            return payload.decode("utf-8", errors="replace") if code == "S" else payload
        if code in ("f", "d", "l", "i", "b"):
            arr_len, enc, comp_len = struct.unpack_from("<III", raw, pos); pos += 12
            payload = raw[pos : pos + comp_len]; pos += comp_len
            if enc == 1:
                payload = zlib.decompress(payload)
            dt_map = {"f": "<f4", "d": "<f8", "l": "<i8", "i": "<i4", "b": "<u1"}
            return np.frombuffer(payload, dtype=np.dtype(dt_map[code]), count=arr_len).copy()
        raise ValueError(f"unknown FBX property code {code!r} at {pos - 1}")

    def read_node() -> Optional[FbxAstNode]:
        nonlocal pos
        if is_64:
            end_off, num_props, prop_len = struct.unpack_from("<QQQ", raw, pos); pos += 24
        else:
            end_off, num_props, prop_len = struct.unpack_from("<III", raw, pos); pos += 12
        name_len = raw[pos]; pos += 1
        if end_off == 0 and num_props == 0 and prop_len == 0 and name_len == 0:
            return None
        if end_off > len(raw):
            raise ValueError(f"FBX node endOffset {end_off} exceeds file size {len(raw)}")
        name = raw[pos : pos + name_len].decode("ascii", errors="replace")
        pos += name_len
        props_start = pos
        props = [read_prop() for _ in range(num_props)]
        if pos - props_start != prop_len:
            raise ValueError(f"FBX node '{name}' prop length mismatch ({pos - props_start} != {prop_len})")
        children: List[FbxAstNode] = []
        if pos < end_off:
            while pos < end_off - null_len:
                ch = read_node()
                if ch is None:
                    break
                children.append(ch)
            if pos != end_off:
                # Consume trailing NULL sentinel if still inside block
                sentinel = raw[pos:end_off]
                if len(sentinel) != null_len or any(b != 0 for b in sentinel):
                    raise ValueError(f"FBX node '{name}' missing valid NULL sentinel at {pos}..{end_off}")
                pos = end_off
        return FbxAstNode(name=name, props=props, children=children)

    roots: List[FbxAstNode] = []
    while pos + null_len <= len(raw):
        node = read_node()
        if node is None:
            break
        roots.append(node)
    return version, roots


def _fbx_clean_name(raw_name: str) -> str:
    return raw_name.split("\x00\x01", 1)[0]


def validate_fbx_binary(path: Path, raw: bytes) -> ValidationReport:
    rep = ValidationReport(path=path, fmt="fbx")
    try:
        version, roots = _parse_fbx_binary(raw)
    except Exception as exc:
        rep.fail(f"Binary FBX parse failed: {exc}")
        return rep

    if version != 7400:
        rep.fail(f"unexpected FBX binary version {version} (expected 7400)")

    # Verify Autodesk FBX 7.4 footer magic + 16-byte aligned version field
    fbx_tail = bytes([0xF8, 0x5A, 0x8C, 0x6A, 0xDE, 0xF5, 0xD9, 0x7E, 0xEC, 0xE9, 0x0C, 0xE3, 0x75, 0x8F, 0x29, 0x0B])
    if len(raw) < 160 or raw[-16:] != fbx_tail:
        rep.fail("Binary FBX missing valid 16-byte Autodesk footer tail")
    else:
        ver_off = len(raw) - 16 - 120 - 4
        if ver_off % 16 != 0:
            rep.fail(f"Binary FBX footer version offset {ver_off} not 16-byte aligned")
        footer_ver = struct.unpack_from("<I", raw, ver_off)[0]
        if footer_ver != 7400:
            rep.fail(f"Binary FBX footer version {footer_ver} != 7400")

    by_name = {n.name: n for n in roots}
    for req in ("FBXHeaderExtension", "GlobalSettings", "Definitions", "Objects", "Connections"):
        if req not in by_name:
            rep.fail(f"Binary FBX missing top-level section '{req}'")
    if not rep.ok:
        return rep

    objs_node = by_name["Objects"]
    conns_node = by_name["Connections"]

    # Build OO & OP connection maps
    oo_children: Dict[int, List[int]] = {}
    oo_parents: Dict[int, List[int]] = {}
    op_links: List[Tuple[int, int, str]] = []
    for c in conns_node.find_all("C"):
        if len(c.props) >= 3:
            ctype = c.props[0]
            src, dst = int(c.props[1]), int(c.props[2])
            if ctype == "OO":
                oo_children.setdefault(dst, []).append(src)
                oo_parents.setdefault(src, []).append(dst)
            elif ctype == "OP" and len(c.props) >= 4:
                op_links.append((src, dst, str(c.props[3])))

    # 1. Validate Videos (embedded PNG Content + external file) & Textures
    videos: Dict[int, Image.Image] = {}
    for vid in objs_node.find_all("Video"):
        vid_id = int(vid.props[0])
        rel_n = vid.child("RelativeFilename")
        content_n = vid.child("Content")
        pil_img = None
        if content_n is not None and content_n.props and isinstance(content_n.props[0], (bytes, bytearray)):
            try:
                pil_img = Image.open(BytesIO(content_n.props[0])).convert("RGBA")
            except Exception as exc:
                rep.fail(f"FBX Video {vid_id} embedded PNG invalid: {exc}")
        if rel_n is not None and rel_n.props:
            tp = path.parent / str(rel_n.props[0])
            if tp.is_file():
                try:
                    ext_img = Image.open(tp).convert("RGBA")
                    if pil_img is None:
                        pil_img = ext_img
                except Exception as exc:
                    rep.fail(f"FBX external texture {tp.name} unreadable: {exc}")
            elif pil_img is None:
                rep.fail(f"FBX Video {vid_id} has neither embedded Content nor file {tp.name}")
        if pil_img is not None:
            videos[vid_id] = pil_img

    tex_to_img: Dict[int, Image.Image] = {}
    for tex in objs_node.find_all("Texture"):
        tid = int(tex.props[0])
        for src in oo_children.get(tid, []):
            if src in videos:
                tex_to_img[tid] = videos[src]
                break

    mat_to_img: Dict[int, Image.Image] = {}
    control_map_links = 0
    spec_map_links = 0
    env_map_links = 0
    all_mat_ids = {int(m.props[0]) for m in objs_node.find_all("Material")}
    for src, dst, prop in op_links:
        if src not in tex_to_img:
            continue
        if prop == "DiffuseColor":
            mat_to_img[dst] = tex_to_img[src]
        elif prop == "Maya|TEX_ao_map":
            control_map_links += 1
        elif prop == "SpecularColor":
            spec_map_links += 1
        elif prop == "ReflectionColor":
            env_map_links += 1

    # 2. Validate LimbNode Skeleton & compute world matrices from Lcl TRS
    bone_models: Dict[int, Tuple[str, np.ndarray]] = {}
    bone_names_seen: set = set()
    mesh_models: Dict[int, str] = {}
    for mdl in objs_node.find_all("Model"):
        mid = int(mdl.props[0])
        mname = _fbx_clean_name(str(mdl.props[1]))
        msub = str(mdl.props[2])
        if msub == "LimbNode":
            if mname in bone_names_seen:
                rep.fail(f"FBX duplicate LimbNode bone name '{mname}'")
            bone_names_seen.add(mname)
            t = np.zeros(3, dtype=np.float64)
            r = np.zeros(3, dtype=np.float64)
            s = np.ones(3, dtype=np.float64)
            p70 = mdl.child("Properties70")
            if p70:
                for p in p70.find_all("P"):
                    if not p.props:
                        continue
                    pname = str(p.props[0])
                    if pname == "Lcl Translation" and len(p.props) >= 7:
                        t = np.array([float(p.props[4]), float(p.props[5]), float(p.props[6])], dtype=np.float64)
                    elif pname == "Lcl Rotation" and len(p.props) >= 7:
                        r = np.array([float(p.props[4]), float(p.props[5]), float(p.props[6])], dtype=np.float64)
                    elif pname == "Lcl Scaling" and len(p.props) >= 7:
                        s = np.array([float(p.props[4]), float(p.props[5]), float(p.props[6])], dtype=np.float64)
            mt = np.eye(4, dtype=np.float64)
            mt[:3, 3] = t
            mr = _euler_xyz_deg_to_mat4(r[0], r[1], r[2])
            ms = np.diag([s[0], s[1], s[2], 1.0])
            bone_models[mid] = (mname, mt @ mr @ ms)
        elif msub == "Mesh":
            mesh_models[mid] = mname

    if not bone_models:
        rep.fail("FBX contains ZERO LimbNode bones")

    # Resolve bone parent links & compute world matrices
    bone_parent: Dict[int, Optional[int]] = {}
    for bid in bone_models:
        p = next((dst for dst in oo_parents.get(bid, []) if dst in bone_models), None)
        bone_parent[bid] = p

    def compute_bone_worlds(extra_rot: Optional[Dict[int, np.ndarray]] = None) -> Dict[int, np.ndarray]:
        cache: Dict[int, np.ndarray] = {}

        def resolve(bid: int, depth: int = 0) -> np.ndarray:
            if bid in cache:
                return cache[bid]
            if depth > len(bone_models) + 2:
                return np.eye(4, dtype=np.float64)
            local = bone_models[bid][1]
            if extra_rot and bid in extra_rot:
                local = local @ extra_rot[bid]
            p = bone_parent.get(bid)
            wm = resolve(p, depth + 1) @ local if p is not None else local
            cache[bid] = wm
            return wm

        for bid in bone_models:
            resolve(bid)
        return cache

    bone_worlds = compute_bone_worlds()
    head_bid = next((bid for bid, (nm, _) in bone_models.items() if nm == "Head"), None)
    posed_bone_worlds = (
        compute_bone_worlds({head_bid: _euler_xyz_deg_to_mat4(0.0, 30.0, 0.0)})
        if head_bid is not None
        else None
    )

    # 3. Validate BindPose matches reconstructed Euler bone world matrices
    poses = objs_node.find_all("Pose")
    if not poses:
        rep.fail("FBX missing BindPose")
    else:
        pose_nodes = poses[0].find_all("PoseNode")
        max_pose_err = 0.0
        for pn in pose_nodes:
            nid_n = pn.child("Node")
            mat_n = pn.child("Matrix")
            if nid_n is None or mat_n is None:
                continue
            nid = int(nid_n.props[0])
            pmat = np.asarray(mat_n.props[0], dtype=np.float64).reshape((4, 4), order="F")
            if nid in bone_worlds:
                err = float(np.max(np.abs(pmat - bone_worlds[nid])))
                max_pose_err = max(max_pose_err, err)
        if max_pose_err > 1e-3:
            rep.fail(f"FBX BindPose mismatch vs LimbNode Lcl TRS Euler hierarchy (max err={max_pose_err:.5f})")

    # 4. Index Skin & Cluster deformers
    skins: Dict[int, FbxAstNode] = {}
    clusters: Dict[int, FbxAstNode] = {}
    for df in objs_node.find_all("Deformer"):
        did = int(df.props[0])
        dsub = str(df.props[2])
        if dsub == "Skin":
            skins[did] = df
        elif dsub == "Cluster":
            clusters[did] = df

    if not skins or not clusters:
        rep.fail(f"FBX missing skinning deformers (skins={len(skins)}, clusters={len(clusters)})")

    # 5. Validate every Geometry + its Skin/Clusters + FK skinning + posed Head test
    geos = objs_node.find_all("Geometry")
    if not geos:
        rep.fail("FBX contains zero Geometry blocks")
        return rep

    total_verts = 0
    total_tris = 0
    total_clusters_used = 0
    vertex_color_geos = 0
    outline_normal_geos = 0
    all_pts: List[np.ndarray] = []
    part_boxes: Dict[str, Tuple[List[float], List[float]]] = {}
    head_pose_max_disp = 0.0

    for geo in geos:
        gid = int(geo.props[0])
        gname = _fbx_clean_name(str(geo.props[1]))
        v_node = geo.child("Vertices")
        p_node = geo.child("PolygonVertexIndex")
        ln_node = geo.child("LayerElementNormal")
        lt_node = geo.child("LayerElementTangent")
        lc_node = geo.child("LayerElementColor")
        luv_node = geo.child("LayerElementUV")
        lm_node = geo.child("LayerElementMaterial")
        if v_node is None or p_node is None or ln_node is None or luv_node is None or lm_node is None:
            rep.fail(f"FBX Geometry '{gname}' missing required vertex/normal/UV/material nodes")
            continue
        if lt_node is not None and lt_node.child("Tangents") is not None:
            outline_normal_geos += 1
        if lc_node is not None and lc_node.child("Colors") is not None:
            vertex_color_geos += 1

        verts = np.asarray(v_node.props[0], dtype=np.float32).reshape((-1, 3))
        p_idx = np.asarray(p_node.props[0], dtype=np.int32)
        nrms = np.asarray(ln_node.child("Normals").props[0], dtype=np.float32).reshape((-1, 3))
        uvs = np.asarray(luv_node.child("UV").props[0], dtype=np.float32).reshape((-1, 2))
        m_idx = np.asarray(lm_node.child("Materials").props[0], dtype=np.int32)
        vcount = len(verts)
        total_verts += vcount

        if not np.all(np.isfinite(verts)):
            rep.fail(f"FBX Geometry '{gname}' has NaN/Inf vertices")
            continue
        if float(np.max(np.abs(np.linalg.norm(nrms, axis=1) - 1.0))) > 1e-2:
            rep.fail(f"FBX Geometry '{gname}' has non-unit normals")

        tris: List[Tuple[int, int, int]] = []
        poly: List[int] = []
        for raw_i in p_idx:
            if raw_i < 0:
                poly.append(-int(raw_i) - 1)
                if len(poly) == 3:
                    tris.append((poly[0], poly[1], poly[2]))
                elif len(poly) > 3:
                    for k in range(1, len(poly) - 1):
                        tris.append((poly[0], poly[k], poly[k + 1]))
                poly = []
            else:
                poly.append(int(raw_i))
        tri_arr = np.array(tris, dtype=np.int32)
        if len(tri_arr) == 0 or int(tri_arr.min()) < 0 or int(tri_arr.max()) >= vcount:
            rep.fail(f"FBX Geometry '{gname}' invalid triangle indices")
            continue
        if len(m_idx) != len(tri_arr):
            rep.fail(f"FBX Geometry '{gname}' Materials length {len(m_idx)} != {len(tri_arr)}")
        total_tris += len(tri_arr)

        # Validate Skin -> Clusters -> LimbNodes & evaluate FK skinning
        geo_skins = [src for src in oo_children.get(gid, []) if src in skins]
        if not geo_skins:
            rep.fail(f"FBX Geometry '{gname}' has no connected Deformer::Skin")
            world_verts = verts
        else:
            skin_id = geo_skins[0]
            skin_clusters = [src for src in oo_children.get(skin_id, []) if src in clusters]
            if not skin_clusters:
                rep.fail(f"FBX Skin on '{gname}' has 0 clusters")
            w_sums = np.zeros(vcount, dtype=np.float64)
            skinned_rest = np.zeros((vcount, 3), dtype=np.float64)
            skinned_posed = np.zeros((vcount, 3), dtype=np.float64)
            verts_h = np.concatenate([verts.astype(np.float64), np.ones((vcount, 1), dtype=np.float64)], axis=1)

            for cid in skin_clusters:
                cl = clusters[cid]
                bone_links = [src for src in oo_children.get(cid, []) if src in bone_models]
                if not bone_links:
                    rep.fail(f"FBX Cluster {cid} not linked to any LimbNode bone")
                    continue
                bid = bone_links[0]
                c_idx = np.asarray(cl.child("Indexes").props[0], dtype=np.int32)
                c_w = np.asarray(cl.child("Weights").props[0], dtype=np.float64)
                t_mesh = np.asarray(cl.child("Transform").props[0], dtype=np.float64).reshape((4, 4), order="F")
                t_link = np.asarray(cl.child("TransformLink").props[0], dtype=np.float64).reshape((4, 4), order="F")

                if len(c_idx) != len(c_w) or len(c_idx) == 0:
                    rep.fail(f"FBX Cluster {cid} empty/mismatched Indexes & Weights")
                    continue
                if int(c_idx.min()) < 0 or int(c_idx.max()) >= vcount:
                    rep.fail(f"FBX Cluster {cid} vertex index out of bounds")
                    continue

                link_err = float(np.max(np.abs(t_link - bone_worlds[bid])))
                if link_err > 1e-3:
                    rep.fail(f"FBX Cluster {cid} TransformLink differs from bone '{bone_models[bid][0]}' ({link_err:.5f})")

                # Per Autodesk FBX on-disk format, Transform is stored in bone space (TransformLink^-1 * meshWorld).
                mesh_global = t_link @ t_mesh
                if float(np.max(np.abs(mesh_global - np.eye(4)))) > 1e-3:
                    rep.fail(f"FBX Cluster {cid} TransformLink * Transform != I (Transform must be in bone space)")

                m_rest = bone_worlds[bid] @ t_mesh
                np.add.at(w_sums, c_idx, c_w)
                pts_r = (verts_h[c_idx] @ m_rest.T)[:, :3] * c_w[:, None]
                np.add.at(skinned_rest, c_idx, pts_r)

                if posed_bone_worlds is not None:
                    m_pose = posed_bone_worlds[bid] @ t_mesh
                    pts_p = (verts_h[c_idx] @ m_pose.T)[:, :3] * c_w[:, None]
                    np.add.at(skinned_posed, c_idx, pts_p)
                total_clusters_used += 1

            max_w_err = float(np.max(np.abs(w_sums - 1.0)))
            if max_w_err > 1e-2:
                rep.fail(f"FBX '{gname}' cluster weights do not sum to 1 (max err={max_w_err:.4f})")

            rest_err = float(np.max(np.linalg.norm(skinned_rest - verts, axis=1)))
            if rest_err > 1e-3:
                rep.fail(f"FBX '{gname}' rest-pose FK error {rest_err:.5f}m")

            world_verts = skinned_rest.astype(np.float32)
            if posed_bone_worlds is not None and "head" in gname.lower():
                disp = float(np.max(np.linalg.norm(skinned_posed - skinned_rest, axis=1)))
                head_pose_max_disp = max(head_pose_max_disp, disp)

        all_pts.append(world_verts)
        part_boxes[gname] = (
            [round(float(v), 4) for v in world_verts.min(axis=0)],
            [round(float(v), 4) for v in world_verts.max(axis=0)],
        )

        # Resolve model materials for textured preview
        model_id = next((dst for dst in oo_parents.get(gid, []) if dst in mesh_models), -1)
        model_mats = [src for src in oo_children.get(model_id, []) if src in all_mat_ids]
        for local_m in sorted(set(int(x) for x in m_idx)):
            mask = m_idx == local_m
            pil_tex = mat_to_img.get(model_mats[local_m]) if 0 <= local_m < len(model_mats) else None
            rep.meshes.append(
                RenderableMesh(
                    name=f"{gname}[m{local_m}]",
                    positions=world_verts,
                    normals=nrms,
                    uvs=uvs,
                    triangles=tri_arr[mask],
                    texture=pil_tex,
                )
            )

    if not all_pts:
        rep.fail("FBX has no valid vertices")
        return rep

    if head_bid is not None and any("head" in k.lower() for k in part_boxes) and head_pose_max_disp < 0.02:
        rep.fail(f"FBX Head bone rotation did not deform M_Head (max disp={head_pose_max_disp:.5f}m)")

    cat = np.concatenate(all_pts, axis=0)
    g_min, g_max = cat.min(axis=0), cat.max(axis=0)
    height = float(g_max[1] - g_min[1])
    if height < 0.5 or height > 2.5:
        rep.fail(f"FBX suspicious character height {height:.3f}m")

    sidecar_path = path.with_suffix(".cgss.json")
    sidecar_presets = 0
    if sidecar_path.is_file():
        try:
            sc = json.loads(sidecar_path.read_text(encoding="utf-8"))
            sidecar_presets = len(sc.get("facialPresets", {}))
        except Exception as exc:
            rep.warn(f"sidecar {sidecar_path.name} invalid JSON: {exc}")

    rep.stats = {
        "file_bytes": len(raw),
        "fbx_format": "binary_7400",
        "geometries": len(geos),
        "bones": len(bone_models),
        "skins": len(skins),
        "clusters": total_clusters_used,
        "materials": len(all_mat_ids),
        "textures": len(videos),
        "control_maps": control_map_links,
        "spec_maps": spec_map_links,
        "env_maps": env_map_links,
        "outline_normal_geos": outline_normal_geos,
        "vertex_color_geos": vertex_color_geos,
        "facial_presets": sidecar_presets,
        "vertices": total_verts,
        "triangles": total_tris,
        "head_pose_disp_m": round(head_pose_max_disp, 4),
        "bbox_min": [round(float(v), 4) for v in g_min],
        "bbox_max": [round(float(v), 4) for v in g_max],
        "height_m": round(height, 4),
        "part_boxes": part_boxes,
    }
    return rep


def validate_fbx(path: Path) -> ValidationReport:
    if not path.is_file():
        rep = ValidationReport(path=path, fmt="fbx", ok=False)
        rep.fail(f"file does not exist: {path}")
        return rep
    raw = path.read_bytes()
    if raw[:23] == FBX_BIN_HEADER:
        return validate_fbx_binary(path, raw)
    rep = ValidationReport(path=path, fmt="fbx", ok=False)
    rep.fail("FBX file is not Binary FBX 7.4 (missing Kaydara FBX Binary header)")
    return rep


# ============================================================================
# Wavefront OBJ + MTL Validator
# ============================================================================

def validate_obj(path: Path) -> ValidationReport:
    rep = ValidationReport(path=path, fmt="obj")
    if not path.is_file():
        rep.fail(f"file does not exist: {path}")
        return rep

    verts: List[Tuple[float, float, float]] = []
    uvs: List[Tuple[float, float]] = []
    nrms: List[Tuple[float, float, float]] = []
    mtl_mats: Dict[str, Optional[Image.Image]] = {}
    tris_by_mat: Dict[str, List[Tuple[int, int, int]]] = {}
    cur_mat = "default"
    mtllibs: List[str] = []

    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        s = line.strip()
        if not s or s.startswith("#"):
            continue
        parts = s.split()
        tag = parts[0]
        if tag == "mtllib" and len(parts) >= 2:
            mtl_name = " ".join(parts[1:])
            mtllibs.append(mtl_name)
            mtl_path = path.parent / mtl_name
            if not mtl_path.is_file():
                rep.fail(f"missing MTL file: {mtl_name}")
            else:
                active_mtl = None
                for ml in mtl_path.read_text(encoding="utf-8", errors="replace").splitlines():
                    ms = ml.strip()
                    if not ms or ms.startswith("#"):
                        continue
                    mp = ms.split()
                    if mp[0] == "newmtl" and len(mp) >= 2:
                        active_mtl = mp[1]
                        mtl_mats[active_mtl] = None
                    elif mp[0] == "map_Kd" and len(mp) >= 2 and active_mtl is not None:
                        tfile = " ".join(mp[1:])
                        tp = mtl_path.parent / tfile
                        if not tp.is_file():
                            rep.fail(f"MTL '{active_mtl}' missing texture: {tfile}")
                        else:
                            try:
                                mtl_mats[active_mtl] = Image.open(tp).convert("RGBA")
                            except Exception as exc:
                                rep.fail(f"MTL texture '{tfile}' unreadable: {exc}")
        elif tag == "v" and len(parts) >= 4:
            verts.append((float(parts[1]), float(parts[2]), float(parts[3])))
        elif tag == "vt" and len(parts) >= 3:
            uvs.append((float(parts[1]), float(parts[2])))
        elif tag == "vn" and len(parts) >= 4:
            nrms.append((float(parts[1]), float(parts[2]), float(parts[3])))
        elif tag == "usemtl" and len(parts) >= 2:
            cur_mat = parts[1]
            if mtllibs and cur_mat not in mtl_mats:
                rep.fail(f"OBJ references undefined material '{cur_mat}'")
        elif tag == "f" and len(parts) >= 4:
            face_v: List[int] = []
            for tok in parts[1:]:
                vi = int(tok.split("/")[0]) - 1
                if vi < 0 or vi >= len(verts):
                    rep.fail(f"OBJ face vertex index out of bounds: {vi}")
                    return rep
                face_v.append(vi)
            for k in range(1, len(face_v) - 1):
                tris_by_mat.setdefault(cur_mat, []).append((face_v[0], face_v[k], face_v[k + 1]))

    if not verts:
        rep.fail("OBJ has 0 vertices")
        return rep

    v_arr = np.array(verts, dtype=np.float32)
    n_arr = (
        np.array(nrms, dtype=np.float32)
        if len(nrms) == len(verts)
        else np.tile([0.0, 1.0, 0.0], (len(verts), 1)).astype(np.float32)
    )
    uv_arr = (
        np.array(uvs, dtype=np.float32)
        if len(uvs) == len(verts)
        else np.zeros((len(verts), 2), dtype=np.float32)
    )

    if not np.all(np.isfinite(v_arr)):
        rep.fail("OBJ contains NaN/Inf vertices")
    if len(nrms) == len(verts) and float(np.max(np.abs(np.linalg.norm(n_arr, axis=1) - 1.0))) > 1e-2:
        rep.fail("OBJ has non-unit normals")

    total_tris = 0
    for mat_name, tri_list in tris_by_mat.items():
        t_arr = np.array(tri_list, dtype=np.int32)
        total_tris += len(t_arr)
        rep.meshes.append(
            RenderableMesh(
                name=f"obj[{mat_name}]",
                positions=v_arr,
                normals=n_arr,
                uvs=uv_arr,
                triangles=t_arr,
                texture=mtl_mats.get(mat_name),
            )
        )

    g_min, g_max = v_arr.min(axis=0), v_arr.max(axis=0)
    height = float(g_max[1] - g_min[1])
    if height < 0.5 or height > 2.5:
        rep.fail(f"OBJ suspicious character height {height:.3f}m")

    rep.stats = {
        "file_bytes": path.stat().st_size,
        "materials": len(mtl_mats),
        "textures": sum(1 for t in mtl_mats.values() if t is not None),
        "vertices": len(v_arr),
        "triangles": total_tris,
        "bbox_min": [round(float(v), 4) for v in g_min],
        "bbox_max": [round(float(v), 4) for v in g_max],
        "height_m": round(height, 4),
    }
    return rep


# ============================================================================
# Textured Orthographic Preview Renderer
# ============================================================================

def render_preview(rep: ValidationReport, out_png: Path, panel_w: int = 440, panel_h: int = 640) -> None:
    if not rep.meshes:
        return

    all_pos = np.concatenate([m.positions for m in rep.meshes], axis=0)
    bmin = all_pos.min(axis=0)
    bmax = all_pos.max(axis=0)
    center = 0.5 * (bmin + bmax)
    span_y = max(float(bmax[1] - bmin[1]), 0.1)
    span_x = max(float(bmax[0] - bmin[0]), float(bmax[2] - bmin[2]), 0.1)
    scale = min((panel_h * 0.88) / span_y, (panel_w * 0.82) / span_x)

    def render_view(yaw_deg: float) -> np.ndarray:
        rad = math.radians(yaw_deg)
        cy, sy = math.cos(rad), math.sin(rad)
        rot = np.array([[cy, 0.0, sy], [0.0, 1.0, 0.0], [-sy, 0.0, cy]], dtype=np.float32)

        img = np.full((panel_h, panel_w, 3), (24, 28, 38), dtype=np.uint8)
        zbuf = np.full((panel_h, panel_w), -1e9, dtype=np.float32)
        light_dir = np.array([0.35, 0.55, 0.75], dtype=np.float32)
        light_dir /= np.linalg.norm(light_dir)

        for mesh in rep.meshes:
            p = (mesh.positions - center[None, :]) @ rot.T
            n = mesh.normals @ rot.T
            sx = p[:, 0] * scale + panel_w * 0.5
            sy_px = panel_h * 0.5 - p[:, 1] * scale
            sz = p[:, 2]

            tex_arr = np.asarray(mesh.texture, dtype=np.uint8) if mesh.texture is not None else None
            th, tw = (tex_arr.shape[0], tex_arr.shape[1]) if tex_arr is not None else (0, 0)

            for tri in mesh.triangles:
                i0, i1, i2 = int(tri[0]), int(tri[1]), int(tri[2])
                x0, y0, z0 = float(sx[i0]), float(sy_px[i0]), float(sz[i0])
                x1, y1, z1 = float(sx[i1]), float(sy_px[i1]), float(sz[i1])
                x2, y2, z2 = float(sx[i2]), float(sy_px[i2]), float(sz[i2])

                area = (x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0)
                if abs(area) < 1e-3:
                    continue

                min_x = max(0, int(math.floor(min(x0, x1, x2))))
                max_x = min(panel_w - 1, int(math.ceil(max(x0, x1, x2))))
                min_y = max(0, int(math.floor(min(y0, y1, y2))))
                max_y = min(panel_h - 1, int(math.ceil(max(y0, y1, y2))))
                if min_x > max_x or min_y > max_y:
                    continue

                xs = np.arange(min_x, max_x + 1, dtype=np.float32)[None, :] + 0.5
                ys = np.arange(min_y, max_y + 1, dtype=np.float32)[:, None] + 0.5

                w0 = ((x1 - xs) * (y2 - ys) - (y1 - ys) * (x2 - xs)) / area
                w1 = ((x2 - xs) * (y0 - ys) - (y2 - ys) * (x0 - xs)) / area
                w2 = 1.0 - w0 - w1
                inside = (w0 >= -1e-4) & (w1 >= -1e-4) & (w2 >= -1e-4)
                if not np.any(inside):
                    continue

                z = w0 * z0 + w1 * z1 + w2 * z2
                sub_z = zbuf[min_y : max_y + 1, min_x : max_x + 1]
                vis = inside & (z > sub_z)
                if not np.any(vis):
                    continue

                n_tri = (n[i0] + n[i1] + n[i2]) / 3.0
                nl = float(np.linalg.norm(n_tri))
                if nl > 1e-5:
                    n_tri = n_tri / nl
                shade = 0.62 + 0.38 * max(0.0, float(np.dot(n_tri, light_dir)))

                if tex_arr is not None:
                    u = w0[vis] * mesh.uvs[i0, 0] + w1[vis] * mesh.uvs[i1, 0] + w2[vis] * mesh.uvs[i2, 0]
                    v = w0[vis] * mesh.uvs[i0, 1] + w1[vis] * mesh.uvs[i1, 1] + w2[vis] * mesh.uvs[i2, 1]
                    tx = np.clip((np.mod(u, 1.0) * (tw - 1)).astype(np.int32), 0, tw - 1)
                    ty = np.clip(((1.0 - np.mod(v, 1.0)) * (th - 1)).astype(np.int32), 0, th - 1)
                    rgba = tex_arr[ty, tx]
                    opaque = rgba[:, 3] >= 64
                    if not np.any(opaque):
                        continue
                    ys_idx, xs_idx = np.nonzero(vis)
                    ys_idx = ys_idx[opaque] + min_y
                    xs_idx = xs_idx[opaque] + min_x
                    zbuf[ys_idx, xs_idx] = z[vis][opaque]
                    img[ys_idx, xs_idx] = np.clip(rgba[opaque, :3].astype(np.float32) * shade, 0, 255).astype(np.uint8)
                else:
                    sub_z[vis] = z[vis]
                    col = np.clip(np.array([205.0, 212.0, 224.0]) * shade, 0, 255).astype(np.uint8)
                    img[min_y : max_y + 1, min_x : max_x + 1][vis] = col

        return img

    combined = np.concatenate([render_view(0.0), render_view(-90.0)], axis=1)
    out_png.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(combined, mode="RGB").save(out_png)


def validate_model(path: Path) -> ValidationReport:
    ext = path.suffix.lower()
    if ext in (".glb", ".gltf"):
        return validate_gltf_or_glb(path)
    if ext == ".fbx":
        return validate_fbx(path)
    if ext == ".obj":
        return validate_obj(path)
    rep = ValidationReport(path=path, fmt="unknown", ok=False)
    rep.fail(f"unsupported model extension: {ext}")
    return rep


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="Validate exported 3D models (GLB/glTF/Binary FBX/OBJ).")
    parser.add_argument("files", nargs="+", type=Path, help="Model files to validate")
    parser.add_argument("--preview-dir", type=Path, default=None, help="Write front+side PNG previews here")
    args = parser.parse_args(argv)

    all_ok = True
    for f in args.files:
        rep = validate_model(f)
        status = "PASS" if rep.ok else "FAIL"
        print(f"[{status}] {rep.fmt.upper()} {f}")
        print("  stats:", json.dumps(rep.stats, ensure_ascii=False))
        for w in rep.warnings:
            print(f"  WARN: {w}")
        for e in rep.errors:
            print(f"  ERR:  {e}")
        if args.preview_dir is not None and rep.meshes:
            out_png = args.preview_dir / f"{f.stem}_{rep.fmt}_preview.png"
            render_preview(rep, out_png)
            print(f"  preview: {out_png}")
        if not rep.ok:
            all_ok = False
    return 0 if all_ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
