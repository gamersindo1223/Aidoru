using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Exports the currently loaded character model to production-ready 3D formats:
    ///   - <b>GLB</b> (single self-contained binary glTF 2.0 with embedded PNG textures
    ///     and one unified skeleton skin)
    ///   - <b>glTF 2.0</b> (<c>.gltf</c> + <c>.bin</c> + deduplicated <c>.png</c>)
    ///   - <b>Binary FBX 7.4</b> (<c>.fbx</c> with full <c>LimbNode</c> skeleton,
    ///     <c>Deformer::Skin</c>/<c>Cluster</c> weights, <c>BindPose</c>, normals, UVs,
    ///     materials, and embedded + external PNG textures — directly importable by
    ///     Blender, Unity, Maya, Unreal, and Roblox Studio)
    ///   - <b>Wavefront OBJ + MTL</b> (<c>.obj</c> + <c>.mtl</c> + <c>.png</c>)
    ///
    /// All formats share a single unified rig builder that:
    ///   1. Converts Unity left-handed (+X right, +Y up, +Z forward) to standard
    ///      right-handed Y-up via reflection <c>S = diag(-1, 1, 1)</c> with flipped
    ///      triangle winding.
    ///   2. Merges the head prefab's duplicate <c>Neck</c>/<c>Head</c> bones cleanly onto
    ///      the body skeleton, strips non-bone mesh holders and wrapper empties, and
    ///      bakes character height scale into clean unit-scale (<c>1,1,1</c>) bone
    ///      positions and rest-pose geometry in meters.
    ///   3. Excludes disabled overlay renderers (such as hidden <c>M_Cheek</c> blush masks)
    ///      and generates unique per-texture material names.
    /// </summary>
    public static class ModelExporter
    {
        const uint GlbMagic = 0x46546C67;       // "glTF"
        const uint GlbVersion = 2;
        const uint GlbChunkJson = 0x4E4F534A;   // "JSON"
        const uint GlbChunkBin = 0x004E4942;    // "BIN\0"

        // ====================================================================
        // Public Entry Points
        // ====================================================================

        public static bool ExportGlb(GameObject root, string outDir, string stem, out string outPath, out string error)
            => ExportGltfInternal(root, outDir, stem, binaryGlb: true, out outPath, out error);

        public static bool ExportGltf(GameObject root, string outDir, string stem, out string outPath, out string error)
            => ExportGltfInternal(root, outDir, stem, binaryGlb: false, out outPath, out error);

        public static bool ExportFbx(GameObject root, string outDir, string stem, out string outPath, out string error)
            => ExportFbxBinaryInternal(root, outDir, stem, out outPath, out error);

        /// <summary>Compatibility alias; writes rigged Binary FBX 7.4.</summary>
        public static bool ExportFbxAscii(GameObject root, string outDir, string stem, out string outPath, out string error)
            => ExportFbxBinaryInternal(root, outDir, stem, out outPath, out error);

        public static bool ExportObj(GameObject root, string outDir, string stem, out string outPath, out string error)
            => ExportObjInternal(root, outDir, stem, out outPath, out error);

        // ====================================================================
        // Unified Clean Rig + Mesh Data Model
        // ====================================================================

        sealed class RigBone
        {
            public string Name;
            public int Parent;          // -1 for single root bone
            public Transform Source;
            public Vector3 WorldPos;    // Right-handed meters, centered at root
            public Quaternion WorldRot; // Right-handed pure rotation
            public Matrix4x4 WorldMat;  // TRS(WorldPos, WorldRot, 1)
            public Matrix4x4 Ibm;       // WorldMat.inverse
            public Vector3 LocalPos;    // Relative to parent bone
            public Quaternion LocalRot; // Relative to parent bone
            public Vector3 LocalEulerFbxDeg;
        }

        sealed class RigMaterial
        {
            public string Name;
            public bool IsBlend;
            public string TextureFile;  // Unique PNG filename (if textured)
            public byte[] TexturePng;   // Decoded PNG bytes (shared across mats with same Texture)
            public int ImageIndex;      // Index into Rig.Images, or -1
        }

        sealed class RigImage
        {
            public string FileName;
            public byte[] PngBytes;
        }

        sealed class RigPart
        {
            public string Name;
            public Vector3[] Positions; // Right-handed world meters (rest pose)
            public Vector3[] Normals;   // Right-handed unit normals
            public Vector2[] Uvs;       // Unity bottom-left V (glTF flips to 1 - v)
            public ushort[] Joints;     // 4 per vertex (indices into Rig.Bones), or null
            public float[] Weights;     // 4 per vertex (normalized to sum 1.0), or null
            public bool HasSkinning => Joints != null && Weights != null;
            public List<int[]> SubTriangles = new List<int[]>(); // Already winding-flipped
            public List<int> SubMaterials = new List<int>();
        }

        sealed class ExportRig
        {
            public readonly List<RigBone> Bones = new List<RigBone>();
            public readonly List<RigMaterial> Materials = new List<RigMaterial>();
            public readonly List<RigImage> Images = new List<RigImage>();
            public readonly List<RigPart> Parts = new List<RigPart>();
        }

        static ExportRig BuildExportRig(GameObject root, out string error)
        {
            error = null;
            if (root == null) { error = "no model loaded"; return null; }

            var rig = new ExportRig();

            // 1. Collect visible enabled SkinnedMeshRenderers (body first) & static MeshRenderers
            var skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(false)
                .Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy &&
                            r.sharedMesh != null && r.sharedMesh.vertexCount > 0)
                .OrderByDescending(r => r.bones != null ? r.bones.Length : 0)
                .ThenBy(r => r.name, StringComparer.Ordinal)
                .ToList();

            var statics = new List<(MeshRenderer Renderer, MeshFilter Filter)>();
            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
                statics.Add((mr, mf));
            }

            if (skinned.Count == 0 && statics.Count == 0)
            {
                error = "no visible mesh renderers on root";
                return null;
            }

            // 2. Centered world frame (removes stage translation/yaw, preserves height scale)
            Vector3 rootPos = root.transform.position;
            Quaternion rootRot = root.transform.rotation;
            Quaternion invRootRot = Quaternion.Inverse(rootRot);
            Matrix4x4 invRootNoScale = Matrix4x4.TRS(rootPos, rootRot, Vector3.one).inverse;

            // 3. Detect duplicate head prefab Neck/Head bones so head merges seamlessly onto body
            Transform bodyNeck = FindFirstNamed(root.transform, "Neck");
            Transform bodyHead = bodyNeck != null ? FindDirectOrNearChild(bodyNeck, "Head") : FindFirstNamed(root.transform, "Head");

            var aliasMap = new Dictionary<Transform, Transform>();
            var skipWrappers = new HashSet<Transform>();
            var meshOnlyHolders = new HashSet<Transform>();

            foreach (var smr in skinned)
            {
                if (smr.transform != root.transform && smr.transform.childCount == 0)
                    meshOnlyHolders.Add(smr.transform);
            }

            if (bodyNeck != null)
            {
                foreach (var t in bodyNeck.GetComponentsInChildren<Transform>(true))
                {
                    if (t == bodyNeck || t == bodyHead) continue;
                    if (t.name.StartsWith("md_chr", StringComparison.OrdinalIgnoreCase) ||
                        t.name == "Position")
                    {
                        skipWrappers.Add(t);
                        aliasMap[t] = bodyNeck;
                    }
                    else if (t.name == "Neck" && Vector3.Distance(t.position, bodyNeck.position) < 0.03f)
                    {
                        skipWrappers.Add(t);
                        aliasMap[t] = bodyNeck;
                    }
                    else if (bodyHead != null && t.name == "Head" && Vector3.Distance(t.position, bodyHead.position) < 0.03f)
                    {
                        skipWrappers.Add(t);
                        aliasMap[t] = bodyHead;
                    }
                }
            }

            Transform ResolveAlias(Transform t)
            {
                while (t != null && aliasMap.TryGetValue(t, out var mapped) && mapped != t)
                    t = mapped;
                return t;
            }

            // 4. Determine clean skeleton root (Position when present, else root) and collect active bones
            Transform skelStart = FindDirectChild(root.transform, "Position") ?? root.transform;
            var keepTransforms = new HashSet<Transform> { skelStart };

            void MarkWithAncestors(Transform t)
            {
                t = ResolveAlias(t);
                while (t != null)
                {
                    if (!skipWrappers.Contains(t) && !meshOnlyHolders.Contains(t))
                        keepTransforms.Add(t);
                    if (t == skelStart || t == root.transform) break;
                    t = ResolveAlias(t.parent);
                }
            }

            // Include every bone referenced by every SkinnedMeshRenderer
            foreach (var smr in skinned)
            {
                if (smr.bones == null) continue;
                foreach (var b in smr.bones)
                    if (b != null) MarkWithAncestors(b);
            }

            // Include active helper/attach/tip bones under the skeleton (excluding disabled/mesh-only nodes)
            foreach (var t in root.GetComponentsInChildren<Transform>(false))
            {
                if (t == root.transform || skipWrappers.Contains(t) || meshOnlyHolders.Contains(t)) continue;
                if (t.GetComponent<SkinnedMeshRenderer>() != null && t.childCount == 0) continue;
                if (t.GetComponent<MeshRenderer>() != null && t.childCount == 0) continue;
                if (IsDescendantOf(t, skelStart) || t == skelStart)
                    MarkWithAncestors(t);
            }

            // Static accessory ancestor bones
            foreach (var st in statics)
            {
                Transform anchor = ResolveAlias(st.Renderer.transform.parent) ?? skelStart;
                MarkWithAncestors(anchor);
            }

            // 5. Build clean parent-before-child bone list with unique names and unit scale (1,1,1)
            var transformToBone = new Dictionary<Transform, int>();
            var usedBoneNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int AddBoneRecursive(Transform t, int parentIdx)
            {
                t = ResolveAlias(t);
                if (t == null) return parentIdx;
                if (transformToBone.TryGetValue(t, out int existing)) return existing;

                int myIdx = parentIdx;
                if (keepTransforms.Contains(t) && !skipWrappers.Contains(t) && !meshOnlyHolders.Contains(t))
                {
                    Vector3 wp = ConvertPos(invRootNoScale.MultiplyPoint3x4(t.position));
                    Quaternion wr = ConvertRot(invRootRot * t.rotation);
                    Matrix4x4 wm = Matrix4x4.TRS(wp, wr, Vector3.one);
                    Matrix4x4 lm = parentIdx >= 0 ? rig.Bones[parentIdx].WorldMat.inverse * wm : wm;
                    Vector3 lp = new Vector3(lm.m03, lm.m13, lm.m23);
                    Quaternion lr = NormalizeQuat(lm.rotation);

                    myIdx = rig.Bones.Count;
                    rig.Bones.Add(new RigBone
                    {
                        Name = UniqueToken(t.name, "Bone_" + myIdx, usedBoneNames),
                        Parent = parentIdx,
                        Source = t,
                        WorldPos = wp,
                        WorldRot = wr,
                        WorldMat = wm,
                        Ibm = wm.inverse,
                        LocalPos = lp,
                        LocalRot = lr,
                        LocalEulerFbxDeg = MatrixToFbxEulerXYZDeg(Matrix4x4.Rotate(lr)),
                    });
                    transformToBone[t] = myIdx;
                }

                // Walk original children (plus any aliased transforms' children that merge onto this bone!)
                for (int c = 0; c < t.childCount; c++)
                    AddBoneRecursive(t.GetChild(c), myIdx);

                foreach (var kv in aliasMap)
                {
                    if (kv.Value == t && kv.Key != t)
                    {
                        for (int c = 0; c < kv.Key.childCount; c++)
                            AddBoneRecursive(kv.Key.GetChild(c), myIdx);
                    }
                }

                return myIdx;
            }

            AddBoneRecursive(skelStart, -1);

            // Guarantee at least one root bone exists
            if (rig.Bones.Count == 0)
            {
                rig.Bones.Add(new RigBone
                {
                    Name = "Root",
                    Parent = -1,
                    Source = root.transform,
                    WorldPos = Vector3.zero,
                    WorldRot = Quaternion.identity,
                    WorldMat = Matrix4x4.identity,
                    Ibm = Matrix4x4.identity,
                    LocalPos = Vector3.zero,
                    LocalRot = Quaternion.identity,
                    LocalEulerFbxDeg = Vector3.zero,
                });
                transformToBone[root.transform] = 0;
            }

            int MapTransformToBone(Transform t)
            {
                t = ResolveAlias(t);
                while (t != null)
                {
                    if (transformToBone.TryGetValue(t, out int idx)) return idx;
                    t = ResolveAlias(t.parent);
                }
                return 0;
            }

            // 6. Register deduplicated materials & PNG images
            var matToIdx = new Dictionary<Material, int>();
            var texToImgIdx = new Dictionary<Texture, int>();
            var usedTexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedMatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int RegisterMaterial(Material mat)
            {
                if (mat == null)
                {
                    if (rig.Materials.Count == 0)
                        rig.Materials.Add(new RigMaterial { Name = "default", ImageIndex = -1 });
                    return 0;
                }
                if (matToIdx.TryGetValue(mat, out int existing)) return existing;

                string shLow = (mat.shader != null ? mat.shader.name : "").ToLowerInvariant();
                bool isBlend = shLow.Contains("transparent") || shLow.Contains("cheek") ||
                               shLow.Contains("splitalpha") || shLow.Contains("additive") ||
                               mat.renderQueue >= 2900;

                int imgIdx = -1;
                string texFile = null;
                byte[] texPng = null;
                if (mat.mainTexture != null)
                {
                    if (!texToImgIdx.TryGetValue(mat.mainTexture, out imgIdx))
                    {
                        byte[] png = EncodeTextureToPng(mat.mainTexture);
                        if (png != null && png.Length > 0)
                        {
                            imgIdx = rig.Images.Count;
                            string fileName = UniquePngName(mat.mainTexture.name, imgIdx, usedTexNames);
                            rig.Images.Add(new RigImage { FileName = fileName, PngBytes = png });
                            texToImgIdx[mat.mainTexture] = imgIdx;
                        }
                        else
                        {
                            imgIdx = -1;
                        }
                    }
                    if (imgIdx >= 0)
                    {
                        texFile = rig.Images[imgIdx].FileName;
                        texPng = rig.Images[imgIdx].PngBytes;
                    }
                }

                int mIdx = rig.Materials.Count;
                string texHint = !string.IsNullOrEmpty(texFile) ? Path.GetFileNameWithoutExtension(texFile) : null;
                rig.Materials.Add(new RigMaterial
                {
                    Name = UniqueMatName(mat.name, texHint, mIdx, usedMatNames),
                    IsBlend = isBlend,
                    TextureFile = texFile,
                    TexturePng = texPng,
                    ImageIndex = imgIdx,
                });
                matToIdx[mat] = mIdx;
                return mIdx;
            }

            // 7. Extract every visible SkinnedMeshRenderer into world-space meters + unified skin weights
            var usedPartNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var smr in skinned)
            {
                var part = ExtractSkinnedPart(smr, invRootNoScale, MapTransformToBone, RegisterMaterial, usedPartNames);
                if (part != null) rig.Parts.Add(part);
            }

            // 8. Extract static MeshRenderer accessories, rigidly skinned (weight 1.0) to their parent bone
            foreach (var st in statics)
            {
                int anchorBone = MapTransformToBone(st.Renderer.transform.parent ?? st.Renderer.transform);
                var part = ExtractStaticPart(st.Renderer, st.Filter.sharedMesh, invRootNoScale, anchorBone, RegisterMaterial, usedPartNames);
                if (part != null) rig.Parts.Add(part);
            }

            if (rig.Parts.Count == 0)
            {
                error = "no readable mesh geometry on model";
                return null;
            }

            if (rig.Materials.Count == 0)
                rig.Materials.Add(new RigMaterial { Name = "default", ImageIndex = -1 });

            return rig;
        }

        static RigPart ExtractSkinnedPart(
            SkinnedMeshRenderer smr,
            Matrix4x4 invRootNoScale,
            Func<Transform, int> mapBone,
            Func<Material, int> registerMat,
            HashSet<string> usedPartNames)
        {
            Mesh src = smr.sharedMesh;
            if (src == null || src.vertexCount == 0) return null;

            bool readable = src.isReadable;
            Vector3[] rawVerts = readable ? src.vertices : null;
            if (rawVerts == null || rawVerts.Length == 0)
            {
                // Fallback for non-readable GPU-only meshes: bake pose and skin rigidly to rootBone/parent
                var baked = new Mesh();
                try
                {
                    smr.BakeMesh(baked, true);
                    Matrix4x4 toRoot = invRootNoScale * smr.transform.localToWorldMatrix;
                    int anchor = mapBone(smr.rootBone != null ? smr.rootBone : smr.transform.parent);
                    return BuildRigidPart(UniqueToken(smr.name, "Mesh", usedPartNames), baked, smr.sharedMaterials, toRoot, anchor, registerMat);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(baked);
                }
            }

            int vc = rawVerts.Length;
            Vector3[] rawNorms = src.normals;
            Vector2[] rawUvs = src.uv;
            BoneWeight[] rawWeights = src.boneWeights;
            Transform[] smrBones = smr.bones ?? Array.Empty<Transform>();
            Matrix4x4[] bindposes = src.bindposes ?? Array.Empty<Matrix4x4>();

            bool hasBones = smrBones.Length > 0 && rawWeights != null && rawWeights.Length == vc;
            int[] localToUnified = hasBones ? new int[smrBones.Length] : null;
            Matrix4x4[] skinMats = hasBones ? new Matrix4x4[smrBones.Length] : null;
            Matrix4x4[] normMats = hasBones ? new Matrix4x4[smrBones.Length] : null;

            if (hasBones)
            {
                for (int b = 0; b < smrBones.Length; b++)
                {
                    Transform bt = smrBones[b];
                    localToUnified[b] = bt != null ? mapBone(bt) : 0;
                    Matrix4x4 bp = b < bindposes.Length ? bindposes[b] : Matrix4x4.identity;
                    Matrix4x4 bm = bt != null ? invRootNoScale * bt.localToWorldMatrix * bp : Matrix4x4.identity;
                    skinMats[b] = bm;
                    normMats[b] = Mathf.Abs(bm.determinant) > 1e-10f ? bm.inverse.transpose : Matrix4x4.identity;
                }
            }

            Matrix4x4 fallbackToRoot = invRootNoScale * smr.transform.localToWorldMatrix;
            Matrix4x4 fallbackNorm = fallbackToRoot.inverse.transpose;
            int fallbackAnchor = mapBone(smr.rootBone != null ? smr.rootBone : smr.transform.parent);

            var positions = new Vector3[vc];
            var normals = new Vector3[vc];
            var uvs = new Vector2[vc];
            var joints = new ushort[vc * 4];
            var weights = new float[vc * 4];

            for (int i = 0; i < vc; i++)
            {
                Vector3 vIn = SanitizeVec3(rawVerts[i]);
                Vector3 nIn = (rawNorms != null && rawNorms.Length == vc) ? SanitizeVec3(rawNorms[i]) : Vector3.up;

                if (hasBones)
                {
                    var bw = rawWeights[i];
                    float w0 = Mathf.Max(0f, bw.weight0);
                    float w1 = Mathf.Max(0f, bw.weight1);
                    float w2 = Mathf.Max(0f, bw.weight2);
                    float w3 = Mathf.Max(0f, bw.weight3);

                    int b0 = (w0 > 0f && bw.boneIndex0 >= 0 && bw.boneIndex0 < smrBones.Length) ? bw.boneIndex0 : -1;
                    int b1 = (w1 > 0f && bw.boneIndex1 >= 0 && bw.boneIndex1 < smrBones.Length) ? bw.boneIndex1 : -1;
                    int b2 = (w2 > 0f && bw.boneIndex2 >= 0 && bw.boneIndex2 < smrBones.Length) ? bw.boneIndex2 : -1;
                    int b3 = (w3 > 0f && bw.boneIndex3 >= 0 && bw.boneIndex3 < smrBones.Length) ? bw.boneIndex3 : -1;

                    if (b0 < 0) w0 = 0f;
                    if (b1 < 0) w1 = 0f;
                    if (b2 < 0) w2 = 0f;
                    if (b3 < 0) w3 = 0f;

                    float sum = w0 + w1 + w2 + w3;
                    if (sum > 1e-6f)
                    {
                        float inv = 1f / sum;
                        w0 *= inv; w1 *= inv; w2 *= inv; w3 *= inv;

                        Vector3 pU = Vector3.zero;
                        Vector3 nU = Vector3.zero;
                        if (b0 >= 0) { pU += skinMats[b0].MultiplyPoint3x4(vIn) * w0; nU += normMats[b0].MultiplyVector(nIn) * w0; }
                        if (b1 >= 0) { pU += skinMats[b1].MultiplyPoint3x4(vIn) * w1; nU += normMats[b1].MultiplyVector(nIn) * w1; }
                        if (b2 >= 0) { pU += skinMats[b2].MultiplyPoint3x4(vIn) * w2; nU += normMats[b2].MultiplyVector(nIn) * w2; }
                        if (b3 >= 0) { pU += skinMats[b3].MultiplyPoint3x4(vIn) * w3; nU += normMats[b3].MultiplyVector(nIn) * w3; }

                        positions[i] = ConvertPos(pU);
                        normals[i] = ConvertNormal(nU);

                        // Merge duplicate unified bone indices (if two merged bones both influenced this vertex)
                        WriteMergedBoneWeights(
                            joints, weights, i * 4,
                            b0 >= 0 ? localToUnified[b0] : 0, w0,
                            b1 >= 0 ? localToUnified[b1] : 0, w1,
                            b2 >= 0 ? localToUnified[b2] : 0, w2,
                            b3 >= 0 ? localToUnified[b3] : 0, w3);
                    }
                    else
                    {
                        positions[i] = ConvertPos(fallbackToRoot.MultiplyPoint3x4(vIn));
                        normals[i] = ConvertNormal(fallbackNorm.MultiplyVector(nIn));
                        joints[i * 4] = (ushort)fallbackAnchor;
                        weights[i * 4] = 1f;
                    }
                }
                else
                {
                    positions[i] = ConvertPos(fallbackToRoot.MultiplyPoint3x4(vIn));
                    normals[i] = ConvertNormal(fallbackNorm.MultiplyVector(nIn));
                    joints[i * 4] = (ushort)fallbackAnchor;
                    weights[i * 4] = 1f;
                }

                if (rawUvs != null && rawUvs.Length == vc)
                {
                    Vector2 uv = rawUvs[i];
                    uvs[i] = new Vector2(
                        float.IsNaN(uv.x) || float.IsInfinity(uv.x) ? 0f : uv.x,
                        float.IsNaN(uv.y) || float.IsInfinity(uv.y) ? 0f : uv.y);
                }
            }

            var part = new RigPart
            {
                Name = UniqueToken(smr.name, "Mesh", usedPartNames),
                Positions = positions,
                Normals = normals,
                Uvs = uvs,
                Joints = joints,
                Weights = weights,
            };

            CollectSubMeshes(src, smr.sharedMaterials, registerMat, part);
            return part.SubTriangles.Count > 0 ? part : null;
        }

        static RigPart ExtractStaticPart(
            MeshRenderer mr, Mesh mesh, Matrix4x4 invRootNoScale, int anchorBone,
            Func<Material, int> registerMat, HashSet<string> usedPartNames)
        {
            if (mesh == null || mesh.vertexCount == 0 || !mesh.isReadable) return null;
            Matrix4x4 toRoot = invRootNoScale * mr.transform.localToWorldMatrix;
            return BuildRigidPart(UniqueToken(mr.name, "Acc", usedPartNames), mesh, mr.sharedMaterials, toRoot, anchorBone, registerMat);
        }

        static RigPart BuildRigidPart(
            string partName, Mesh mesh, Material[] sharedMats, Matrix4x4 toRoot, int anchorBone,
            Func<Material, int> registerMat)
        {
            var rawVerts = mesh.vertices;
            if (rawVerts == null || rawVerts.Length == 0) return null;
            int vc = rawVerts.Length;
            var rawNorms = mesh.normals;
            var rawUvs = mesh.uv;
            Matrix4x4 normMat = toRoot.inverse.transpose;

            var positions = new Vector3[vc];
            var normals = new Vector3[vc];
            var uvs = new Vector2[vc];
            var joints = new ushort[vc * 4];
            var weights = new float[vc * 4];

            for (int i = 0; i < vc; i++)
            {
                positions[i] = ConvertPos(toRoot.MultiplyPoint3x4(SanitizeVec3(rawVerts[i])));
                Vector3 n = (rawNorms != null && rawNorms.Length == vc) ? SanitizeVec3(rawNorms[i]) : Vector3.up;
                normals[i] = ConvertNormal(normMat.MultiplyVector(n));
                if (rawUvs != null && rawUvs.Length == vc)
                {
                    Vector2 uv = rawUvs[i];
                    uvs[i] = new Vector2(
                        float.IsNaN(uv.x) || float.IsInfinity(uv.x) ? 0f : uv.x,
                        float.IsNaN(uv.y) || float.IsInfinity(uv.y) ? 0f : uv.y);
                }
                joints[i * 4] = (ushort)anchorBone;
                weights[i * 4] = 1f;
            }

            var part = new RigPart
            {
                Name = partName,
                Positions = positions,
                Normals = normals,
                Uvs = uvs,
                Joints = joints,
                Weights = weights,
            };
            CollectSubMeshes(mesh, sharedMats, registerMat, part);
            return part.SubTriangles.Count > 0 ? part : null;
        }

        static void CollectSubMeshes(Mesh mesh, Material[] sharedMats, Func<Material, int> registerMat, RigPart part)
        {
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                var tris = mesh.GetTriangles(sub);
                if (tris == null || tris.Length < 3) continue;
                var flipped = new int[tris.Length];
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    flipped[t] = tris[t];
                    flipped[t + 1] = tris[t + 2];
                    flipped[t + 2] = tris[t + 1];
                }
                Material mat = (sharedMats != null && sub < sharedMats.Length) ? sharedMats[sub] : null;
                part.SubTriangles.Add(flipped);
                part.SubMaterials.Add(registerMat(mat));
            }
        }

        static void WriteMergedBoneWeights(
            ushort[] joints, float[] weights, int off,
            int j0, float w0, int j1, float w1, int j2, float w2, int j3, float w3)
        {
            int count = 0;
            int[] mj = new int[4];
            float[] mw = new float[4];

            void Add(int j, float w)
            {
                if (w <= 0f) return;
                for (int k = 0; k < count; k++)
                {
                    if (mj[k] == j) { mw[k] += w; return; }
                }
                if (count < 4) { mj[count] = j; mw[count] = w; count++; }
            }

            Add(j0, w0); Add(j1, w1); Add(j2, w2); Add(j3, w3);
            if (count == 0)
            {
                joints[off] = 0; weights[off] = 1f;
                return;
            }

            float sum = 0f;
            for (int k = 0; k < count; k++) sum += mw[k];
            float inv = sum > 1e-6f ? 1f / sum : 1f;
            for (int k = 0; k < count; k++)
            {
                joints[off + k] = (ushort)mj[k];
                weights[off + k] = mw[k] * inv;
            }
        }

        // ====================================================================
        // glTF 2.0 & GLB Exporter (Single Unified Armature & Skin)
        // ====================================================================

        static bool ExportGltfInternal(GameObject root, string outDir, string stem, bool binaryGlb,
                                       out string outPath, out string error)
        {
            outPath = null;
            error = null;
            string stage = "rig";
            try
            {
                var rig = BuildExportRig(root, out error);
                if (rig == null) return false;
                Directory.CreateDirectory(outDir);

                var bin = new MemoryStream();
                var bufferViews = new List<string>();
                var accessors = new List<string>();
                var nodesJson = new List<string>();
                var meshesJson = new List<string>();
                var materialsJson = new List<string>();
                var texturesJson = new List<string>();
                var imagesJson = new List<string>();

                // 1. Images & Materials
                stage = "materials";
                foreach (var img in rig.Images)
                {
                    if (binaryGlb)
                    {
                        int bv = AddBufferView(bin, bufferViews, img.PngBytes, 0);
                        imagesJson.Add($"{{\"bufferView\":{bv},\"mimeType\":\"image/png\"}}");
                    }
                    else
                    {
                        File.WriteAllBytes(Path.Combine(outDir, img.FileName), img.PngBytes);
                        imagesJson.Add($"{{\"uri\":\"{Escape(img.FileName)}\"}}");
                    }
                }

                var imgToTex = new Dictionary<int, int>();
                foreach (var mat in rig.Materials)
                {
                    string alphaExtra = mat.IsBlend ? ",\"alphaMode\":\"BLEND\",\"doubleSided\":true" : "";
                    if (mat.ImageIndex >= 0)
                    {
                        if (!imgToTex.TryGetValue(mat.ImageIndex, out int texIdx))
                        {
                            texIdx = texturesJson.Count;
                            texturesJson.Add($"{{\"sampler\":0,\"source\":{mat.ImageIndex}}}");
                            imgToTex[mat.ImageIndex] = texIdx;
                        }
                        materialsJson.Add(
                            $"{{\"name\":\"{Escape(mat.Name)}\",\"pbrMetallicRoughness\":{{\"baseColorTexture\":{{\"index\":{texIdx}}},\"metallicFactor\":0,\"roughnessFactor\":0.9}}{alphaExtra}}}");
                    }
                    else
                    {
                        materialsJson.Add(
                            $"{{\"name\":\"{Escape(mat.Name)}\",\"pbrMetallicRoughness\":{{\"metallicFactor\":0,\"roughnessFactor\":0.9}}{alphaExtra}}}");
                    }
                }

                // 2. Unified Bone Nodes (indices 0 .. rig.Bones.Count - 1)
                stage = "skeleton";
                int boneCount = rig.Bones.Count;
                var childrenOf = new List<int>[boneCount];
                for (int i = 0; i < boneCount; i++) childrenOf[i] = new List<int>();
                for (int i = 1; i < boneCount; i++)
                {
                    int p = rig.Bones[i].Parent;
                    if (p >= 0 && p < boneCount) childrenOf[p].Add(i);
                }

                var jointIndices = new int[boneCount];
                var ibms = new List<Matrix4x4>(boneCount);
                for (int i = 0; i < boneCount; i++)
                {
                    var b = rig.Bones[i];
                    jointIndices[i] = i;
                    ibms.Add(b.Ibm);

                    var fields = new List<string> { $"\"name\":\"{Escape(b.Name)}\"" };
                    if (childrenOf[i].Count > 0)
                        fields.Add($"\"children\":[{string.Join(",", childrenOf[i])}]");
                    if (b.LocalPos.sqrMagnitude > 1e-12f)
                        fields.Add($"\"translation\":[{F(b.LocalPos.x)},{F(b.LocalPos.y)},{F(b.LocalPos.z)}]");
                    if (Mathf.Abs(b.LocalRot.x) > 1e-6f || Mathf.Abs(b.LocalRot.y) > 1e-6f ||
                        Mathf.Abs(b.LocalRot.z) > 1e-6f || Mathf.Abs(b.LocalRot.w - 1f) > 1e-6f)
                        fields.Add($"\"rotation\":[{F(b.LocalRot.x)},{F(b.LocalRot.y)},{F(b.LocalRot.z)},{F(b.LocalRot.w)}]");
                    nodesJson.Add("{" + string.Join(",", fields) + "}");
                }

                int ibmBv = AddBufferView(bin, bufferViews, WriteMatrices(ibms), 0);
                int ibmAcc = AddAccessor(accessors, ibmBv, 5126, boneCount, "MAT4");
                string skinJson = $"{{\"name\":\"{Escape(Sanitize(stem))}_Armature\",\"skeleton\":0,\"joints\":[{string.Join(",", jointIndices)}],\"inverseBindMatrices\":{ibmAcc}}}";

                // 3. Skinned Mesh Nodes (glTF 2.0 §5.22: scene-root identity nodes bound to skin 0)
                stage = "meshes";
                var sceneRoots = new List<int> { 0 };
                foreach (var part in rig.Parts)
                {
                    int vc = part.Positions.Length;
                    Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
                    Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
                    for (int i = 0; i < vc; i++)
                    {
                        min = Vector3.Min(min, part.Positions[i]);
                        max = Vector3.Max(max, part.Positions[i]);
                    }

                    int posAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, WriteVec3(part.Positions), 34962), 5126, vc, "VEC3", min, max);
                    int nrmAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, WriteVec3(part.Normals), 34962), 5126, vc, "VEC3");

                    var gltfUvs = new Vector2[vc];
                    for (int i = 0; i < vc; i++)
                        gltfUvs[i] = new Vector2(part.Uvs[i].x, 1f - part.Uvs[i].y);
                    int uvAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, WriteVec2(gltfUvs), 34962), 5126, vc, "VEC2");

                    var jBytes = new byte[vc * 8];
                    var wBytes = new byte[vc * 16];
                    for (int i = 0; i < vc * 4; i++)
                    {
                        WriteU16(jBytes, i * 2, part.Joints[i]);
                        WriteF32(wBytes, i * 4, part.Weights[i]);
                    }
                    int jntAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, jBytes, 34962), 5123, vc, "VEC4");
                    int wtAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, wBytes, 34962), 5126, vc, "VEC4");

                    var prims = new List<string>();
                    for (int s = 0; s < part.SubTriangles.Count; s++)
                    {
                        int idxAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, WriteU32(part.SubTriangles[s]), 34963), 5125, part.SubTriangles[s].Length, "SCALAR");
                        prims.Add(
                            $"{{\"attributes\":{{\"POSITION\":{posAcc},\"NORMAL\":{nrmAcc},\"TEXCOORD_0\":{uvAcc},\"JOINTS_0\":{jntAcc},\"WEIGHTS_0\":{wtAcc}}},\"indices\":{idxAcc},\"material\":{part.SubMaterials[s]}}}");
                    }

                    int meshIdx = meshesJson.Count;
                    meshesJson.Add($"{{\"name\":\"{Escape(part.Name)}\",\"primitives\":[{string.Join(",", prims)}]}}");

                    int meshNodeIdx = nodesJson.Count;
                    nodesJson.Add($"{{\"name\":\"{Escape(part.Name)}\",\"mesh\":{meshIdx},\"skin\":0}}");
                    sceneRoots.Add(meshNodeIdx);
                }

                while ((bin.Length & 3) != 0) bin.WriteByte(0);
                byte[] binBytes = bin.ToArray();

                // 4. Write GLB or glTF + .bin
                stage = "write";
                string safeStem = Sanitize(stem);
                var gltf = new StringBuilder();
                gltf.Append("{\n  \"asset\": {\"version\": \"2.0\", \"generator\": \"CGSSViewer\"},\n");
                gltf.Append($"  \"scene\": 0,\n  \"scenes\": [{{\"nodes\": [{string.Join(",", sceneRoots)}]}}],\n");
                gltf.Append($"  \"nodes\": [{string.Join(",", nodesJson)}],\n");
                gltf.Append($"  \"skins\": [{skinJson}],\n");
                gltf.Append($"  \"meshes\": [{string.Join(",", meshesJson)}],\n");
                gltf.Append($"  \"materials\": [{string.Join(",", materialsJson)}],\n");
                if (texturesJson.Count > 0)
                {
                    gltf.Append("  \"samplers\": [{\"magFilter\":9729,\"minFilter\":9987,\"wrapS\":10497,\"wrapT\":10497}],\n");
                    gltf.Append($"  \"textures\": [{string.Join(",", texturesJson)}],\n");
                }
                if (imagesJson.Count > 0)
                    gltf.Append($"  \"images\": [{string.Join(",", imagesJson)}],\n");

                if (binaryGlb)
                {
                    gltf.Append($"  \"buffers\": [{{\"byteLength\": {binBytes.Length}}}],\n");
                }
                else
                {
                    string binFile = safeStem + ".bin";
                    File.WriteAllBytes(Path.Combine(outDir, binFile), binBytes);
                    gltf.Append($"  \"buffers\": [{{\"uri\": \"{Escape(binFile)}\", \"byteLength\": {binBytes.Length}}}],\n");
                }
                gltf.Append($"  \"bufferViews\": [{string.Join(",", bufferViews)}],\n");
                gltf.Append($"  \"accessors\": [{string.Join(",", accessors)}]\n}}\n");

                if (binaryGlb)
                {
                    byte[] jsonBytes = Encoding.UTF8.GetBytes(gltf.ToString());
                    int jsonPad = (4 - (jsonBytes.Length & 3)) & 3;
                    int jsonChunkLen = jsonBytes.Length + jsonPad;
                    uint totalLen = (uint)(12 + 8 + jsonChunkLen + 8 + binBytes.Length);

                    outPath = Path.Combine(outDir, safeStem + ".glb");
                    using (var fs = File.Create(outPath))
                    using (var bw = new BinaryWriter(fs))
                    {
                        bw.Write(GlbMagic);
                        bw.Write(GlbVersion);
                        bw.Write(totalLen);

                        bw.Write((uint)jsonChunkLen);
                        bw.Write(GlbChunkJson);
                        bw.Write(jsonBytes);
                        for (int p = 0; p < jsonPad; p++) bw.Write((byte)0x20);

                        bw.Write((uint)binBytes.Length);
                        bw.Write(GlbChunkBin);
                        bw.Write(binBytes);
                    }
                }
                else
                {
                    outPath = Path.Combine(outDir, safeStem + ".gltf");
                    File.WriteAllText(outPath, gltf.ToString(), new UTF8Encoding(false));
                }

                Debug.Log($"[export] wrote {outPath} ({rig.Parts.Count} meshes, {rig.Bones.Count} bones, {rig.Images.Count} textures)");
                return true;
            }
            catch (Exception e)
            {
                error = $"[{stage}] {e.GetType().Name}: {e.Message}";
                Debug.LogError("[export] " + error);
                return false;
            }
        }

        // ====================================================================
        // Rigged Binary FBX 7.4 Exporter (LimbNode + Skin + Cluster + BindPose)
        // ====================================================================

        static readonly byte[] FbxBinaryHeader =
        {
            (byte)'K', (byte)'a', (byte)'y', (byte)'d', (byte)'a', (byte)'r', (byte)'a', (byte)' ',
            (byte)'F', (byte)'B', (byte)'X', (byte)' ', (byte)'B', (byte)'i', (byte)'n', (byte)'a',
            (byte)'r', (byte)'y', (byte)' ', (byte)' ', 0x00, 0x1A, 0x00,
        };

        static readonly byte[] FbxFileIdBytes =
        {
            0x28, 0xB3, 0x2A, 0xEB, 0xB6, 0x24, 0xCC, 0xC2,
            0xBF, 0xC8, 0xB0, 0x2A, 0xA9, 0x2B, 0xFC, 0xF1,
        };

        static readonly byte[] FbxFooterId =
        {
            0xFA, 0xBC, 0xAB, 0x09, 0xD0, 0xC8, 0xD4, 0x66,
            0xB1, 0x76, 0xFB, 0x83, 0x1C, 0xF7, 0x26, 0x7E,
        };

        static readonly byte[] FbxFooterTail =
        {
            0xF8, 0x5A, 0x8C, 0x6A, 0xDE, 0xF5, 0xD9, 0x7E,
            0xEC, 0xE9, 0x0C, 0xE3, 0x75, 0x8F, 0x29, 0x0B,
        };

        static readonly byte[] FbxNullRecord = new byte[13];

        sealed class FbxNode
        {
            public readonly string Name;
            public readonly List<object> Props = new List<object>();
            public readonly List<FbxNode> Children = new List<FbxNode>();
            public bool ForceBlock;

            public FbxNode(string name, params object[] props)
            {
                Name = name;
                if (props != null) Props.AddRange(props);
            }

            public FbxNode Add(string name, params object[] props)
            {
                var child = new FbxNode(name, props);
                Children.Add(child);
                return child;
            }

            public FbxNode AddBlock(string name, params object[] props)
            {
                var child = new FbxNode(name, props) { ForceBlock = true };
                Children.Add(child);
                return child;
            }
        }

        static bool ExportFbxBinaryInternal(GameObject root, string outDir, string stem, out string outPath, out string error)
        {
            outPath = null;
            error = null;
            try
            {
                var rig = BuildExportRig(root, out error);
                if (rig == null) return false;
                Directory.CreateDirectory(outDir);

                // Write PNG textures beside .fbx AND embed them inside Video.Content
                foreach (var img in rig.Images)
                    File.WriteAllBytes(Path.Combine(outDir, img.FileName), img.PngBytes);

                long nextId = 1000000L;
                long docId = nextId++;

                // Allocate deterministic IDs for bones, materials, textures, meshes, skins, clusters
                int boneCount = rig.Bones.Count;
                var boneAttrIds = new long[boneCount];
                var boneModelIds = new long[boneCount];
                for (int i = 0; i < boneCount; i++)
                {
                    boneAttrIds[i] = nextId++;
                    boneModelIds[i] = nextId++;
                }

                var matIds = new long[rig.Materials.Count];
                var vidIds = new long[rig.Images.Count];
                var texIds = new long[rig.Images.Count];
                for (int i = 0; i < rig.Images.Count; i++)
                {
                    vidIds[i] = nextId++;
                    texIds[i] = nextId++;
                }
                for (int i = 0; i < rig.Materials.Count; i++)
                    matIds[i] = nextId++;

                // Pre-group per-bone clusters for every mesh part
                var partClusters = new List<Dictionary<int, (List<int> Indices, List<double> Weights)>>(rig.Parts.Count);
                int totalDeformers = 0;
                foreach (var part in rig.Parts)
                {
                    var clusters = new Dictionary<int, (List<int>, List<double>)>();
                    if (part.HasSkinning)
                    {
                        int vc = part.Positions.Length;
                        for (int v = 0; v < vc; v++)
                        {
                            for (int k = 0; k < 4; k++)
                            {
                                float w = part.Weights[v * 4 + k];
                                if (w <= 1e-6f) continue;
                                int b = part.Joints[v * 4 + k];
                                if (!clusters.TryGetValue(b, out var list))
                                {
                                    list = (new List<int>(), new List<double>());
                                    clusters[b] = list;
                                }
                                list.Item1.Add(v);
                                list.Item2.Add(w);
                            }
                        }
                    }
                    partClusters.Add(clusters);
                    if (clusters.Count > 0)
                        totalDeformers += 1 + clusters.Count; // 1 Skin + N Clusters
                }

                int totalModels = boneCount + rig.Parts.Count;
                int totalObjects = 1 + totalModels + boneCount + rig.Parts.Count +
                                   rig.Materials.Count + rig.Images.Count * 2 + totalDeformers + 1;

                var rootNodes = new List<FbxNode>();

                // 1. FBXHeaderExtension (fixed CreationTime matching Autodesk FileId/FooterId checksum pair)
                var hdr = new FbxNode("FBXHeaderExtension");
                hdr.Add("FBXHeaderVersion", 1003);
                hdr.Add("FBXVersion", 7400);
                hdr.Add("EncryptionType", 0);
                var ts = hdr.Add("CreationTimeStamp");
                ts.Add("Version", 1000);
                ts.Add("Year", 1970);
                ts.Add("Month", 1);
                ts.Add("Day", 1);
                ts.Add("Hour", 10);
                ts.Add("Minute", 0);
                ts.Add("Second", 0);
                ts.Add("Millisecond", 0);
                hdr.Add("Creator", "CGSSViewer");
                rootNodes.Add(hdr);

                rootNodes.Add(new FbxNode("FileId", FbxFileIdBytes));
                rootNodes.Add(new FbxNode("CreationTime", "1970-01-01 10:00:00:000"));
                rootNodes.Add(new FbxNode("Creator", "CGSSViewer"));

                // 2. GlobalSettings (Right-Handed Y-Up, 1 unit = 1 meter -> UnitScaleFactor = 100 cm)
                var gs = new FbxNode("GlobalSettings");
                gs.Add("Version", 1000);
                var gsP = gs.AddBlock("Properties70");
                gsP.Add("P", "UpAxis", "int", "Integer", "", 1);
                gsP.Add("P", "UpAxisSign", "int", "Integer", "", 1);
                gsP.Add("P", "FrontAxis", "int", "Integer", "", 2);
                gsP.Add("P", "FrontAxisSign", "int", "Integer", "", 1);
                gsP.Add("P", "CoordAxis", "int", "Integer", "", 0);
                gsP.Add("P", "CoordAxisSign", "int", "Integer", "", 1);
                gsP.Add("P", "OriginalUpAxis", "int", "Integer", "", 1);
                gsP.Add("P", "OriginalUpAxisSign", "int", "Integer", "", 1);
                gsP.Add("P", "UnitScaleFactor", "double", "Number", "", 100.0);
                gsP.Add("P", "OriginalUnitScaleFactor", "double", "Number", "", 100.0);
                gsP.Add("P", "TimeMode", "enum", "", "", 6);
                rootNodes.Add(gs);

                // 3. Documents & References
                var docs = new FbxNode("Documents");
                docs.Add("Count", 1);
                var docNode = docs.Add("Document", docId, "", "Scene");
                var docP = docNode.AddBlock("Properties70");
                docP.Add("P", "SourceObject", "object", "", "");
                docP.Add("P", "ActiveAnimStackName", "KString", "", "", "");
                docNode.Add("RootNode", 0L);
                rootNodes.Add(docs);

                rootNodes.Add(new FbxNode("References") { ForceBlock = true });

                // 4. Definitions
                var defs = new FbxNode("Definitions");
                defs.Add("Version", 100);
                defs.Add("Count", totalObjects);
                defs.Add("ObjectType", "GlobalSettings").Add("Count", 1);
                defs.Add("ObjectType", "Model").Add("Count", totalModels);
                defs.Add("ObjectType", "NodeAttribute").Add("Count", boneCount);
                defs.Add("ObjectType", "Geometry").Add("Count", rig.Parts.Count);
                defs.Add("ObjectType", "Material").Add("Count", rig.Materials.Count);
                if (rig.Images.Count > 0)
                {
                    defs.Add("ObjectType", "Texture").Add("Count", rig.Images.Count);
                    defs.Add("ObjectType", "Video").Add("Count", rig.Images.Count);
                }
                if (totalDeformers > 0)
                    defs.Add("ObjectType", "Deformer").Add("Count", totalDeformers);
                defs.Add("ObjectType", "Pose").Add("Count", 1);
                rootNodes.Add(defs);

                // 5. Objects + Connections
                var objs = new FbxNode("Objects") { ForceBlock = true };
                var conns = new FbxNode("Connections") { ForceBlock = true };

                // 5a. Skeleton Bones (NodeAttribute::LimbNode + Model::LimbNode)
                for (int i = 0; i < boneCount; i++)
                {
                    var b = rig.Bones[i];
                    var attr = objs.Add("NodeAttribute", boneAttrIds[i], FbxObjName(b.Name, "NodeAttribute"), "LimbNode");
                    attr.AddBlock("Properties70").Add("P", "Size", "double", "Number", "", 0.05);
                    attr.Add("TypeFlags", "Skeleton");

                    var mdl = objs.Add("Model", boneModelIds[i], FbxObjName(b.Name, "Model"), "LimbNode");
                    mdl.Add("Version", 232);
                    var mp = mdl.AddBlock("Properties70");
                    mp.Add("P", "RotationActive", "bool", "", "", 1);
                    mp.Add("P", "InheritType", "enum", "", "", 1);
                    mp.Add("P", "Lcl Translation", "Lcl Translation", "", "A",
                           (double)b.LocalPos.x, (double)b.LocalPos.y, (double)b.LocalPos.z);
                    mp.Add("P", "Lcl Rotation", "Lcl Rotation", "", "A",
                           (double)b.LocalEulerFbxDeg.x, (double)b.LocalEulerFbxDeg.y, (double)b.LocalEulerFbxDeg.z);
                    mp.Add("P", "Lcl Scaling", "Lcl Scaling", "", "A", 1.0, 1.0, 1.0);
                    mdl.Add("Shading", true);
                    mdl.Add("Culling", "CullingOff");

                    conns.Add("C", "OO", boneAttrIds[i], boneModelIds[i]);
                    long parentModelId = (b.Parent >= 0 && b.Parent < boneCount) ? boneModelIds[b.Parent] : 0L;
                    conns.Add("C", "OO", boneModelIds[i], parentModelId);
                }

                // 5b. Videos & Textures (deduplicated per image, with embedded PNG Content)
                for (int i = 0; i < rig.Images.Count; i++)
                {
                    var img = rig.Images[i];
                    var vid = objs.Add("Video", vidIds[i], FbxObjName(img.FileName, "Video"), "Clip");
                    vid.Add("Type", "Clip");
                    vid.AddBlock("Properties70").Add("P", "Path", "KString", "XRefUrl", "", img.FileName);
                    vid.Add("UseMipMap", 0);
                    vid.Add("Filename", img.FileName);
                    vid.Add("RelativeFilename", img.FileName);
                    vid.Add("Content", img.PngBytes);

                    var tex = objs.Add("Texture", texIds[i], FbxObjName(img.FileName, "Texture"), "");
                    tex.Add("Type", "TextureVideoClip");
                    tex.Add("Version", 202);
                    tex.Add("TextureName", FbxObjName(img.FileName, "Texture"));
                    var tp = tex.AddBlock("Properties70");
                    tp.Add("P", "CurrentTextureBlendMode", "enum", "", "", 0);
                    tp.Add("P", "UVSet", "KString", "", "", "UVMap");
                    tp.Add("P", "UseMaterial", "bool", "", "", 1);
                    tex.Add("Media", FbxObjName(img.FileName, "Video"));
                    tex.Add("FileName", img.FileName);
                    tex.Add("RelativeFilename", img.FileName);
                    tex.Add("ModelUVTranslation", 0.0, 0.0);
                    tex.Add("ModelUVScaling", 1.0, 1.0);
                    tex.Add("Texture_Alpha_Source", "None");

                    conns.Add("C", "OO", vidIds[i], texIds[i]);
                }

                // 5c. Materials
                for (int i = 0; i < rig.Materials.Count; i++)
                {
                    var m = rig.Materials[i];
                    var mat = objs.Add("Material", matIds[i], FbxObjName(m.Name, "Material"), "");
                    mat.Add("Version", 102);
                    mat.Add("ShadingModel", "phong");
                    mat.Add("MultiLayer", 0);
                    var mp = mat.AddBlock("Properties70");
                    mp.Add("P", "DiffuseColor", "Color", "", "A", 1.0, 1.0, 1.0);
                    mp.Add("P", "DiffuseFactor", "Number", "", "A", 1.0);
                    mp.Add("P", "AmbientColor", "Color", "", "A", 0.2, 0.2, 0.2);
                    mp.Add("P", "SpecularColor", "Color", "", "A", 0.05, 0.05, 0.05);
                    mp.Add("P", "SpecularFactor", "Number", "", "A", 0.05);
                    mp.Add("P", "Shininess", "Number", "", "A", 8.0);
                    mp.Add("P", "Opacity", "Number", "", "A", 1.0);

                    if (m.ImageIndex >= 0 && m.ImageIndex < texIds.Length)
                        conns.Add("C", "OP", texIds[m.ImageIndex], matIds[i], "DiffuseColor");
                }

                // 5d. Geometries, Mesh Models & Skinning Deformers
                var meshModelIds = new long[rig.Parts.Count];
                double[] identityMat16 = MatrixToFbxDouble16(Matrix4x4.identity);

                for (int pIdx = 0; pIdx < rig.Parts.Count; pIdx++)
                {
                    var part = rig.Parts[pIdx];
                    long geoId = nextId++;
                    long meshModelId = nextId++;
                    meshModelIds[pIdx] = meshModelId;

                    int vc = part.Positions.Length;
                    var vArr = new double[vc * 3];
                    var nArr = new double[vc * 3];
                    var uvArr = new double[vc * 2];
                    for (int i = 0; i < vc; i++)
                    {
                        vArr[i * 3 + 0] = part.Positions[i].x;
                        vArr[i * 3 + 1] = part.Positions[i].y;
                        vArr[i * 3 + 2] = part.Positions[i].z;
                        nArr[i * 3 + 0] = part.Normals[i].x;
                        nArr[i * 3 + 1] = part.Normals[i].y;
                        nArr[i * 3 + 2] = part.Normals[i].z;
                        uvArr[i * 2 + 0] = part.Uvs[i].x;
                        uvArr[i * 2 + 1] = part.Uvs[i].y;
                    }

                    int totalTriIndices = 0;
                    foreach (var tris in part.SubTriangles) totalTriIndices += (tris.Length / 3) * 3;

                    var polyIdx = new int[totalTriIndices];
                    var uvIdx = new int[totalTriIndices];
                    var polyMatLocal = new int[totalTriIndices / 3];
                    var usedLocalMats = new List<int>();
                    var globalToLocalMat = new Dictionary<int, int>();

                    int writePos = 0;
                    int polyPos = 0;
                    for (int s = 0; s < part.SubTriangles.Count; s++)
                    {
                        int gm = part.SubMaterials[s];
                        if (!globalToLocalMat.TryGetValue(gm, out int lm))
                        {
                            lm = usedLocalMats.Count;
                            usedLocalMats.Add(gm);
                            globalToLocalMat[gm] = lm;
                        }
                        var tris = part.SubTriangles[s];
                        for (int t = 0; t + 2 < tris.Length; t += 3)
                        {
                            int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                            polyIdx[writePos] = a;
                            polyIdx[writePos + 1] = b;
                            polyIdx[writePos + 2] = -c - 1;
                            uvIdx[writePos] = a;
                            uvIdx[writePos + 1] = b;
                            uvIdx[writePos + 2] = c;
                            writePos += 3;
                            polyMatLocal[polyPos++] = lm;
                        }
                    }

                    var geo = objs.Add("Geometry", geoId, FbxObjName(part.Name, "Geometry"), "Mesh");
                    geo.AddBlock("Properties70");
                    geo.Add("GeometryVersion", 124);
                    geo.Add("Vertices", vArr);
                    geo.Add("PolygonVertexIndex", polyIdx);

                    var ln = geo.Add("LayerElementNormal", 0);
                    ln.Add("Version", 101);
                    ln.Add("Name", "");
                    ln.Add("MappingInformationType", "ByVertice");
                    ln.Add("ReferenceInformationType", "Direct");
                    ln.Add("Normals", nArr);

                    var luv = geo.Add("LayerElementUV", 0);
                    luv.Add("Version", 101);
                    luv.Add("Name", "UVMap");
                    luv.Add("MappingInformationType", "ByPolygonVertex");
                    luv.Add("ReferenceInformationType", "IndexToDirect");
                    luv.Add("UV", uvArr);
                    luv.Add("UVIndex", uvIdx);

                    var lmat = geo.Add("LayerElementMaterial", 0);
                    lmat.Add("Version", 101);
                    lmat.Add("Name", "");
                    lmat.Add("MappingInformationType", "ByPolygon");
                    lmat.Add("ReferenceInformationType", "IndexToDirect");
                    lmat.Add("Materials", polyMatLocal);

                    var layer = geo.Add("Layer", 0);
                    layer.Add("Version", 100);
                    var leN = layer.Add("LayerElement"); leN.Add("Type", "LayerElementNormal"); leN.Add("TypedIndex", 0);
                    var leU = layer.Add("LayerElement"); leU.Add("Type", "LayerElementUV"); leU.Add("TypedIndex", 0);
                    var leM = layer.Add("LayerElement"); leM.Add("Type", "LayerElementMaterial"); leM.Add("TypedIndex", 0);

                    var mdl = objs.Add("Model", meshModelId, FbxObjName(part.Name, "Model"), "Mesh");
                    mdl.Add("Version", 232);
                    var mp = mdl.AddBlock("Properties70");
                    mp.Add("P", "Lcl Translation", "Lcl Translation", "", "A", 0.0, 0.0, 0.0);
                    mp.Add("P", "Lcl Rotation", "Lcl Rotation", "", "A", 0.0, 0.0, 0.0);
                    mp.Add("P", "Lcl Scaling", "Lcl Scaling", "", "A", 1.0, 1.0, 1.0);
                    mdl.Add("Shading", true);
                    mdl.Add("Culling", "CullingOff");

                    conns.Add("C", "OO", geoId, meshModelId);
                    conns.Add("C", "OO", meshModelId, 0L);
                    foreach (int gm in usedLocalMats)
                        conns.Add("C", "OO", matIds[gm], meshModelId);

                    // Deformer::Skin + Deformer::Cluster per influencing bone
                    var clusters = partClusters[pIdx];
                    if (clusters.Count > 0)
                    {
                        long skinId = nextId++;
                        var skin = objs.Add("Deformer", skinId, FbxObjName(part.Name + "_Skin", "Deformer"), "Skin");
                        skin.Add("Version", 101);
                        skin.Add("Link_DeformAcuracy", 50.0);
                        conns.Add("C", "OO", skinId, geoId);

                        foreach (var kv in clusters.OrderBy(k => k.Key))
                        {
                            int boneIdx = kv.Key;
                            if (boneIdx < 0 || boneIdx >= boneCount) continue;
                            long clId = nextId++;
                            var cl = objs.Add("Deformer", clId, FbxObjName(rig.Bones[boneIdx].Name + "_Cluster", "SubDeformer"), "Cluster");
                            cl.Add("Version", 100);
                            cl.Add("UserData", "", "");
                            cl.Add("Indexes", kv.Value.Indices.ToArray());
                            cl.Add("Weights", kv.Value.Weights.ToArray());
                            // Per Autodesk FBX 7.4 on-disk format: Transform is stored in bone space
                            // (boneWorld^-1 * meshWorld), while TransformLink is boneWorld.
                            cl.Add("Transform", MatrixToFbxDouble16(rig.Bones[boneIdx].Ibm));
                            cl.Add("TransformLink", MatrixToFbxDouble16(rig.Bones[boneIdx].WorldMat));
                            cl.Add("TransformAssociateModel", identityMat16);

                            conns.Add("C", "OO", clId, skinId);
                            conns.Add("C", "OO", boneModelIds[boneIdx], clId);
                        }
                    }
                }

                // 5e. BindPose (every bone + every mesh)
                long poseId = nextId++;
                var pose = objs.Add("Pose", poseId, FbxObjName("BindPose", "Pose"), "BindPose");
                pose.Add("Type", "BindPose");
                pose.Add("Version", 100);
                pose.Add("NbPoseNodes", boneCount + rig.Parts.Count);
                for (int i = 0; i < boneCount; i++)
                {
                    var pn = pose.Add("PoseNode");
                    pn.Add("Node", boneModelIds[i]);
                    pn.Add("Matrix", MatrixToFbxDouble16(rig.Bones[i].WorldMat));
                }
                for (int i = 0; i < rig.Parts.Count; i++)
                {
                    var pn = pose.Add("PoseNode");
                    pn.Add("Node", meshModelIds[i]);
                    pn.Add("Matrix", identityMat16);
                }

                rootNodes.Add(objs);
                rootNodes.Add(conns);

                // 6. Serialize Binary FBX 7.4 stream
                outPath = Path.Combine(outDir, Sanitize(stem) + ".fbx");
                using (var fs = File.Create(outPath))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(FbxBinaryHeader);
                    bw.Write((uint)7400);

                    foreach (var n in rootNodes)
                        WriteFbxNode(bw, n);

                    // Top-level null sentinel
                    bw.Write(FbxNullRecord);

                    // Standard Autodesk FBX 7.4 footer: FooterId + 4 zeros + 16-byte align + 7400 + 120 zeros + tail
                    bw.Write(FbxFooterId);
                    bw.Write((uint)0);
                    long pos = fs.Position;
                    int pad = (int)((16 - (pos & 15)) & 15);
                    for (int i = 0; i < pad; i++) bw.Write((byte)0);
                    bw.Write((uint)7400);
                    for (int i = 0; i < 120; i++) bw.Write((byte)0);
                    bw.Write(FbxFooterTail);
                }

                Debug.Log($"[export] wrote {outPath} (Binary FBX 7.4: {rig.Parts.Count} meshes, {boneCount} bones, {totalDeformers} deformers, {rig.Images.Count} textures)");
                return true;
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                Debug.LogException(e);
                return false;
            }
        }

        static string FbxObjName(string name, string fbxClass) => name + "\0\x01" + fbxClass;

        static void WriteFbxNode(BinaryWriter bw, FbxNode node)
        {
            long headerPos = bw.BaseStream.Position;
            bw.Write((uint)0); // endOffset placeholder
            bw.Write((uint)node.Props.Count);
            bw.Write((uint)0); // propertyListLen placeholder

            byte[] nameBytes = Encoding.ASCII.GetBytes(node.Name);
            bw.Write((byte)nameBytes.Length);
            bw.Write(nameBytes);

            long propsStart = bw.BaseStream.Position;
            foreach (object prop in node.Props)
                WriteFbxProp(bw, prop);
            long propsEnd = bw.BaseStream.Position;

            bool hasBlock = node.Children.Count > 0 || node.ForceBlock || node.Props.Count == 0;
            foreach (var child in node.Children)
                WriteFbxNode(bw, child);
            if (hasBlock)
                bw.Write(FbxNullRecord);

            long endPos = bw.BaseStream.Position;
            bw.BaseStream.Position = headerPos;
            bw.Write((uint)endPos);
            bw.Write((uint)node.Props.Count);
            bw.Write((uint)(propsEnd - propsStart));
            bw.BaseStream.Position = endPos;
        }

        static void WriteFbxProp(BinaryWriter bw, object prop)
        {
            switch (prop)
            {
                case bool b:
                    bw.Write((byte)'C');
                    bw.Write((byte)(b ? 1 : 0));
                    break;
                case short s:
                    bw.Write((byte)'Y');
                    bw.Write(s);
                    break;
                case int i:
                    bw.Write((byte)'I');
                    bw.Write(i);
                    break;
                case long l:
                    bw.Write((byte)'L');
                    bw.Write(l);
                    break;
                case float f:
                    bw.Write((byte)'F');
                    bw.Write(f);
                    break;
                case double d:
                    bw.Write((byte)'D');
                    bw.Write(d);
                    break;
                case string str:
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(str);
                    bw.Write((byte)'S');
                    bw.Write((uint)bytes.Length);
                    bw.Write(bytes);
                    break;
                }
                case byte[] raw:
                    bw.Write((byte)'R');
                    bw.Write((uint)raw.Length);
                    bw.Write(raw);
                    break;
                case int[] iarr:
                {
                    var bytes = new byte[iarr.Length * 4];
                    Buffer.BlockCopy(iarr, 0, bytes, 0, bytes.Length);
                    bw.Write((byte)'i');
                    bw.Write((uint)iarr.Length);
                    bw.Write((uint)0); // encoding = uncompressed
                    bw.Write((uint)bytes.Length);
                    bw.Write(bytes);
                    break;
                }
                case double[] darr:
                {
                    var bytes = new byte[darr.Length * 8];
                    Buffer.BlockCopy(darr, 0, bytes, 0, bytes.Length);
                    bw.Write((byte)'d');
                    bw.Write((uint)darr.Length);
                    bw.Write((uint)0); // encoding = uncompressed
                    bw.Write((uint)bytes.Length);
                    bw.Write(bytes);
                    break;
                }
                case float[] farr:
                {
                    var bytes = new byte[farr.Length * 4];
                    Buffer.BlockCopy(farr, 0, bytes, 0, bytes.Length);
                    bw.Write((byte)'f');
                    bw.Write((uint)farr.Length);
                    bw.Write((uint)0);
                    bw.Write((uint)bytes.Length);
                    bw.Write(bytes);
                    break;
                }
                default:
                    throw new NotSupportedException($"Unsupported FBX property type: {prop?.GetType().Name ?? "null"}");
            }
        }

        static double[] MatrixToFbxDouble16(Matrix4x4 m)
        {
            // Column-major 4x4 (translation sits at indices 12, 13, 14)
            var d = new double[16];
            for (int col = 0; col < 4; col++)
                for (int row = 0; row < 4; row++)
                    d[col * 4 + row] = m[row, col];
            return d;
        }

        /// <summary>
        /// Decomposes a right-handed rotation matrix into FBX eEulerXYZ degrees
        /// satisfying <c>Rz(z) * Ry(y) * Rx(x) == M</c>.
        /// </summary>
        static Vector3 MatrixToFbxEulerXYZDeg(Matrix4x4 m)
        {
            float sy = Mathf.Clamp(-m.m20, -1f, 1f);
            float ry = Mathf.Asin(sy);
            float rx, rz;
            if (Mathf.Abs(Mathf.Cos(ry)) > 1e-5f)
            {
                rx = Mathf.Atan2(m.m21, m.m22);
                rz = Mathf.Atan2(m.m10, m.m00);
            }
            else
            {
                rx = Mathf.Atan2(-m.m12, m.m11);
                rz = 0f;
            }
            return new Vector3(rx * Mathf.Rad2Deg, ry * Mathf.Rad2Deg, rz * Mathf.Rad2Deg);
        }

        // ====================================================================
        // Wavefront OBJ + MTL Exporter (Universal Static Mesh + Textures)
        // ====================================================================

        static bool ExportObjInternal(GameObject root, string outDir, string stem, out string outPath, out string error)
        {
            outPath = null;
            error = null;
            try
            {
                var rig = BuildExportRig(root, out error);
                if (rig == null) return false;
                Directory.CreateDirectory(outDir);

                foreach (var img in rig.Images)
                    File.WriteAllBytes(Path.Combine(outDir, img.FileName), img.PngBytes);

                string safeStem = Sanitize(stem);
                string mtlFile = safeStem + ".mtl";
                var mtl = new StringBuilder();
                mtl.AppendLine("# Exported by CGSSViewer");
                foreach (var m in rig.Materials)
                {
                    mtl.AppendLine($"newmtl {SanitizeObjToken(m.Name)}");
                    mtl.AppendLine("Ka 0.2 0.2 0.2");
                    mtl.AppendLine("Kd 1.0 1.0 1.0");
                    mtl.AppendLine("Ks 0.05 0.05 0.05");
                    mtl.AppendLine("d 1.0");
                    if (!string.IsNullOrEmpty(m.TextureFile))
                        mtl.AppendLine($"map_Kd {m.TextureFile}");
                    mtl.AppendLine();
                }
                File.WriteAllText(Path.Combine(outDir, mtlFile), mtl.ToString(), new UTF8Encoding(false));

                var obj = new StringBuilder(1 << 18);
                obj.AppendLine("# Exported by CGSSViewer (Right-Handed Y-Up, meters)");
                obj.AppendLine($"mtllib {mtlFile}");

                int baseIndex = 1;
                foreach (var part in rig.Parts)
                {
                    obj.AppendLine($"o {SanitizeObjToken(part.Name)}");
                    for (int i = 0; i < part.Positions.Length; i++)
                    {
                        var v = part.Positions[i];
                        obj.AppendLine($"v {F(v.x)} {F(v.y)} {F(v.z)}");
                    }
                    for (int i = 0; i < part.Uvs.Length; i++)
                    {
                        var uv = part.Uvs[i];
                        obj.AppendLine($"vt {F(uv.x)} {F(uv.y)}");
                    }
                    for (int i = 0; i < part.Normals.Length; i++)
                    {
                        var n = part.Normals[i];
                        obj.AppendLine($"vn {F(n.x)} {F(n.y)} {F(n.z)}");
                    }

                    for (int s = 0; s < part.SubTriangles.Count; s++)
                    {
                        var mat = rig.Materials[part.SubMaterials[s]];
                        obj.AppendLine($"usemtl {SanitizeObjToken(mat.Name)}");
                        var tris = part.SubTriangles[s];
                        for (int i = 0; i + 2 < tris.Length; i += 3)
                        {
                            int a = baseIndex + tris[i];
                            int b = baseIndex + tris[i + 1];
                            int c = baseIndex + tris[i + 2];
                            obj.AppendLine($"f {a}/{a}/{a} {b}/{b}/{b} {c}/{c}/{c}");
                        }
                    }
                    baseIndex += part.Positions.Length;
                }

                outPath = Path.Combine(outDir, safeStem + ".obj");
                File.WriteAllText(outPath, obj.ToString(), new UTF8Encoding(false));
                Debug.Log($"[export] wrote {outPath} ({rig.Parts.Count} meshes, {rig.Materials.Count} materials)");
                return true;
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                Debug.LogException(e);
                return false;
            }
        }

        // ====================================================================
        // Helpers: Transform Search, Coordinate Conversion, PNG Readback, Binary
        // ====================================================================

        static Transform FindDirectChild(Transform parent, string name)
        {
            if (parent == null) return null;
            for (int i = 0; i < parent.childCount; i++)
                if (parent.GetChild(i).name == name) return parent.GetChild(i);
            return null;
        }

        static Transform FindDirectOrNearChild(Transform parent, string name)
        {
            var direct = FindDirectChild(parent, name);
            if (direct != null) return direct;
            foreach (var t in parent.GetComponentsInChildren<Transform>(true))
                if (t != parent && t.name == name) return t;
            return null;
        }

        static Transform FindFirstNamed(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        static bool IsDescendantOf(Transform t, Transform ancestor)
        {
            while (t != null)
            {
                if (t == ancestor) return true;
                t = t.parent;
            }
            return false;
        }

        static Vector3 ConvertPos(Vector3 p) => new Vector3(-p.x, p.y, p.z);

        static Vector3 ConvertNormal(Vector3 n)
        {
            n = SanitizeVec3(n);
            var r = new Vector3(-n.x, n.y, n.z);
            float sq = r.sqrMagnitude;
            return sq > 1e-10f ? r / Mathf.Sqrt(sq) : Vector3.up;
        }

        static Quaternion ConvertRot(Quaternion q) => NormalizeQuat(new Quaternion(q.x, -q.y, -q.z, q.w));

        static Quaternion NormalizeQuat(Quaternion q)
        {
            float mag = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (mag < 1e-8f || float.IsNaN(mag)) return Quaternion.identity;
            float inv = 1f / mag;
            if (q.w < 0f) inv = -inv;
            return new Quaternion(q.x * inv, q.y * inv, q.z * inv, q.w * inv);
        }

        static Vector3 SanitizeVec3(Vector3 v) => new Vector3(
            float.IsNaN(v.x) || float.IsInfinity(v.x) ? 0f : v.x,
            float.IsNaN(v.y) || float.IsInfinity(v.y) ? 0f : v.y,
            float.IsNaN(v.z) || float.IsInfinity(v.z) ? 0f : v.z);

        static byte[] EncodeTextureToPng(Texture source)
        {
            if (source == null) return null;
            if (source is Texture2D t2d && t2d.isReadable)
            {
                try { return t2d.EncodeToPNG(); }
                catch (Exception) { }
            }

            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D copy = null;
            try
            {
                int w = Mathf.Max(1, source.width);
                int h = Mathf.Max(1, source.height);
                rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                RenderTexture.active = rt;
                Graphics.Blit(source, rt);
                copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                copy.Apply();
                return copy.EncodeToPNG();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[export] texture '{source.name}' PNG readback failed: {e.Message}");
                return null;
            }
            finally
            {
                RenderTexture.active = prev;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (copy != null) UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        static string UniqueToken(string raw, string fallback, HashSet<string> used)
        {
            string baseName = SanitizeObjToken(string.IsNullOrWhiteSpace(raw) ? fallback : raw);
            string cand = baseName;
            int n = 1;
            while (!used.Add(cand))
                cand = $"{baseName}_{n++}";
            return cand;
        }

        static string UniquePngName(string rawName, int index, HashSet<string> used)
        {
            string stem = Sanitize(string.IsNullOrWhiteSpace(rawName) ? $"tex_{index}" : rawName);
            string cand = stem + ".png";
            int n = 1;
            while (!used.Add(cand))
                cand = $"{stem}_{n++}.png";
            return cand;
        }

        static string CleanMatName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "material";
            const string suffix = " (Instance)";
            return raw.EndsWith(suffix, StringComparison.Ordinal)
                ? raw.Substring(0, raw.Length - suffix.Length)
                : raw;
        }

        static string UniqueMatName(string rawMat, string texHint, int index, HashSet<string> used)
        {
            string baseName = SanitizeObjToken(CleanMatName(string.IsNullOrEmpty(rawMat) ? $"mat_{index}" : rawMat));
            if (!string.IsNullOrEmpty(texHint))
                baseName = baseName + "_" + SanitizeObjToken(texHint);
            string cand = baseName;
            int n = 1;
            while (!used.Add(cand))
                cand = $"{baseName}_{n++}";
            return cand;
        }

        static string SanitizeObjToken(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "mesh";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
                sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' ? c : '_');
            return sb.ToString();
        }

        static int AddBufferView(MemoryStream bin, List<string> views, byte[] data, int target)
        {
            while ((bin.Length & 3) != 0) bin.WriteByte(0);
            int off = (int)bin.Length;
            bin.Write(data, 0, data.Length);
            int idx = views.Count;
            string t = target > 0 ? $",\"target\":{target}" : "";
            views.Add($"{{\"buffer\":0,\"byteOffset\":{off},\"byteLength\":{data.Length}{t}}}");
            return idx;
        }

        static int AddAccessor(List<string> accessors, int bv, int compType, int count, string type,
                               Vector3? min = null, Vector3? max = null)
        {
            int idx = accessors.Count;
            string mm = min.HasValue && max.HasValue
                ? $",\"min\":[{FExact(min.Value.x)},{FExact(min.Value.y)},{FExact(min.Value.z)}],\"max\":[{FExact(max.Value.x)},{FExact(max.Value.y)},{FExact(max.Value.z)}]"
                : "";
            accessors.Add($"{{\"bufferView\":{bv},\"componentType\":{compType},\"count\":{count},\"type\":\"{type}\"{mm}}}");
            return idx;
        }

        static byte[] WriteVec3(Vector3[] arr)
        {
            var b = new byte[arr.Length * 12];
            for (int i = 0; i < arr.Length; i++)
            {
                WriteF32(b, i * 12 + 0, arr[i].x);
                WriteF32(b, i * 12 + 4, arr[i].y);
                WriteF32(b, i * 12 + 8, arr[i].z);
            }
            return b;
        }

        static byte[] WriteVec2(Vector2[] arr)
        {
            var b = new byte[arr.Length * 8];
            for (int i = 0; i < arr.Length; i++)
            {
                WriteF32(b, i * 8 + 0, arr[i].x);
                WriteF32(b, i * 8 + 4, arr[i].y);
            }
            return b;
        }

        static byte[] WriteU32(int[] arr)
        {
            var b = new byte[arr.Length * 4];
            for (int i = 0; i < arr.Length; i++)
            {
                uint v = (uint)arr[i];
                b[i * 4 + 0] = (byte)v;
                b[i * 4 + 1] = (byte)(v >> 8);
                b[i * 4 + 2] = (byte)(v >> 16);
                b[i * 4 + 3] = (byte)(v >> 24);
            }
            return b;
        }

        static byte[] WriteMatrices(List<Matrix4x4> mats)
        {
            var b = new byte[mats.Count * 64];
            for (int i = 0; i < mats.Count; i++)
            {
                var m = mats[i];
                for (int col = 0; col < 4; col++)
                    for (int row = 0; row < 4; row++)
                        WriteF32(b, i * 64 + (col * 4 + row) * 4, m[row, col]);
            }
            return b;
        }

        static void WriteU16(byte[] b, int off, ushort v)
        {
            b[off] = (byte)v;
            b[off + 1] = (byte)(v >> 8);
        }

        static void WriteF32(byte[] b, int off, float v)
        {
            var bytes = BitConverter.GetBytes(v);
            Buffer.BlockCopy(bytes, 0, b, off, 4);
        }

        static string FExact(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v) || v == 0f) return "0";
            return v.ToString("G9", CultureInfo.InvariantCulture);
        }

        static string F(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return "0";
            if (Mathf.Abs(v) < 1e-7f) return "0";
            return v.ToString("G9", CultureInfo.InvariantCulture);
        }

        static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

        static string Sanitize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "model";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Trim();
        }
    }
}
