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
    /// Exports an assembled 3D character (visible SkinnedMeshRenderers + static MeshRenderer
    /// accessories, skeleton hierarchy, per-mesh skins, normalized skin weights, right-handed
    /// coordinate conversion, unit normals, UVs, materials, and PNG textures) to:
    ///   - Binary glTF 2.0 (.glb, single self-contained file)
    ///   - glTF 2.0 (.gltf + .bin + .png)
    ///   - ASCII FBX 7.4 (.fbx + .png, posed/world-aligned with normals, UVs, and materials)
    ///   - Wavefront OBJ (.obj + .mtl + .png)
    /// </summary>
    public static class ModelExporter
    {
        const uint GlbMagic = 0x46546C67;       // "glTF"
        const uint GlbVersion = 2;
        const uint GlbChunkJson = 0x4E4F534A;   // "JSON"
        const uint GlbChunkBin = 0x004E4942;    // "BIN\0"

        public static bool ExportGlb(GameObject root, string outDir, string stem, out string outPath, out string error)
            => ExportGltfInternal(root, outDir, stem, binaryGlb: true, out outPath, out error);

        public static bool ExportGltf(GameObject root, string outDir, string stem, out string outPath, out string error)
            => ExportGltfInternal(root, outDir, stem, binaryGlb: false, out outPath, out error);

        static bool ExportGltfInternal(GameObject root, string outDir, string stem, bool binaryGlb,
                                       out string outPath, out string error)
        {
            outPath = null;
            error = null;
            string stage = "start";
            try
            {
                if (root == null) { error = "no model loaded"; return false; }

                Directory.CreateDirectory(outDir);

                var skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(false)
                    .Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy &&
                                r.sharedMesh != null && r.sharedMesh.vertexCount > 0)
                    // Put the primary body mesh (most bones) first so skins[0] is the main rig.
                    .OrderByDescending(r => r.bones != null ? r.bones.Length : 0)
                    .ThenByDescending(r => r.sharedMesh.vertexCount)
                    .ToList();

                var statics = root.GetComponentsInChildren<MeshRenderer>(false)
                    .Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy)
                    .Select(r => (Renderer: r, Filter: r.GetComponent<MeshFilter>()))
                    .Where(x => x.Filter != null && x.Filter.sharedMesh != null && x.Filter.sharedMesh.vertexCount > 0)
                    .ToList();

                if (skinned.Count == 0 && statics.Count == 0)
                {
                    error = "no visible mesh renderers on root";
                    return false;
                }

                // Collect transform hierarchy (index 0 == root)
                var allTransforms = root.GetComponentsInChildren<Transform>(true);
                var nodeIndex = new Dictionary<Transform, int>(allTransforms.Length);
                for (int i = 0; i < allTransforms.Length; i++)
                    nodeIndex[allTransforms[i]] = i;

                var bin = new MemoryStream();
                var bufferViews = new List<string>();
                var accessors = new List<string>();
                var meshesJson = new List<string>();
                var skinsJson = new List<string>();
                var materialsJson = new List<string>();
                var texturesJson = new List<string>();
                var imagesJson = new List<string>();
                var nodesJson = new List<string>();
                var sceneRootNodes = new List<int> { 0 };

                // ----------------------------------------------------------------
                // 1. Export materials & textures (RenderTexture-safe PNG encoding)
                // ----------------------------------------------------------------
                stage = "materials";
                var matToIndex = new Dictionary<Material, int>();
                var texToImageIdx = new Dictionary<Texture, int>();
                var usedTexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                var usedMatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                void RegisterMaterial(Material mat)
                {
                    if (mat == null || matToIndex.ContainsKey(mat)) return;
                    int matIdx = materialsJson.Count;
                    matToIndex[mat] = matIdx;

                    string shLow = (mat.shader != null ? mat.shader.name : "").ToLowerInvariant();
                    bool isBlend = shLow.Contains("transparent") || shLow.Contains("cheek") ||
                                   shLow.Contains("splitalpha") || shLow.Contains("additive");
                    string alphaExtra = isBlend ? ",\"alphaMode\":\"BLEND\",\"doubleSided\":true" : "";

                    Texture tex = mat.mainTexture;
                    string uniqueName = UniqueMatName(mat.name, tex != null ? tex.name : null, matIdx, usedMatNames);
                    if (tex != null)
                    {
                        if (!texToImageIdx.TryGetValue(tex, out int imgIdx))
                        {
                            byte[] png = EncodeTextureToPng(tex);
                            if (png != null && png.Length > 0)
                            {
                                imgIdx = imagesJson.Count;
                                if (binaryGlb)
                                {
                                    int imgBv = AddBufferView(bin, bufferViews, png, 0);
                                    imagesJson.Add($"{{\"bufferView\":{imgBv},\"mimeType\":\"image/png\"}}");
                                }
                                else
                                {
                                    string texFile = UniquePngName(tex.name, imagesJson.Count, usedTexNames);
                                    File.WriteAllBytes(Path.Combine(outDir, texFile), png);
                                    imagesJson.Add($"{{\"uri\":\"{Escape(texFile)}\"}}");
                                }
                                texToImageIdx[tex] = imgIdx;
                            }
                            else
                            {
                                imgIdx = -1;
                            }
                        }

                        if (imgIdx >= 0)
                        {
                            int texIdx = texturesJson.Count;
                            texturesJson.Add($"{{\"sampler\":0,\"source\":{imgIdx}}}");
                            materialsJson.Add(
                                $"{{\"name\":\"{Escape(uniqueName)}\",\"pbrMetallicRoughness\":{{\"baseColorTexture\":{{\"index\":{texIdx}}},\"metallicFactor\":0,\"roughnessFactor\":0.9}}{alphaExtra}}}");
                            return;
                        }
                    }

                    materialsJson.Add(
                        $"{{\"name\":\"{Escape(uniqueName)}\",\"pbrMetallicRoughness\":{{\"metallicFactor\":0,\"roughnessFactor\":0.9}}{alphaExtra}}}");
                }

                foreach (var smr in skinned)
                    foreach (var mat in smr.sharedMaterials)
                        RegisterMaterial(mat);
                foreach (var st in statics)
                    foreach (var mat in st.Renderer.sharedMaterials)
                        RegisterMaterial(mat);

                if (materialsJson.Count == 0)
                    materialsJson.Add("{\"name\":\"default\",\"pbrMetallicRoughness\":{\"metallicFactor\":0,\"roughnessFactor\":0.9}}");

                // ----------------------------------------------------------------
                // 2. Build base transform hierarchy nodes (Right-Handed glTF TRS)
                // ----------------------------------------------------------------
                stage = "nodes";
                var childrenOf = new List<int>[allTransforms.Length];
                for (int i = 0; i < allTransforms.Length; i++) childrenOf[i] = new List<int>();
                for (int i = 1; i < allTransforms.Length; i++)
                {
                    if (allTransforms[i].parent != null && nodeIndex.TryGetValue(allTransforms[i].parent, out int pIdx))
                        childrenOf[pIdx].Add(i);
                }

                // Static meshes attach directly to their Transform node.
                var staticMeshForNode = new Dictionary<int, int>();
                stage = "static-meshes";
                foreach (var st in statics)
                {
                    int meshIdx = AppendGltfMesh(
                        st.Filter.sharedMesh, st.Renderer.sharedMaterials, null, null,
                        bin, bufferViews, accessors, meshesJson, matToIndex);
                    if (meshIdx >= 0 && nodeIndex.TryGetValue(st.Renderer.transform, out int nIdx))
                        staticMeshForNode[nIdx] = meshIdx;
                }

                for (int i = 0; i < allTransforms.Length; i++)
                {
                    var t = allTransforms[i];
                    var parts = new List<string> { $"\"name\":\"{Escape(t.name)}\"" };
                    if (childrenOf[i].Count > 0) parts.Add($"\"children\":[{string.Join(",", childrenOf[i])}]");
                    if (staticMeshForNode.TryGetValue(i, out int smIdx)) parts.Add($"\"mesh\":{smIdx}");

                    // Center exported root at origin (keep height scale, reset stage world offset/yaw).
                    Vector3 lp = i == 0 ? Vector3.zero : ConvertPos(t.localPosition);
                    Quaternion lr = i == 0 ? Quaternion.identity : ConvertRot(t.localRotation);
                    Vector3 ls = t.localScale;
                    if (lp.sqrMagnitude > 1e-12f)
                        parts.Add($"\"translation\":[{F(lp.x)},{F(lp.y)},{F(lp.z)}]");
                    if (Mathf.Abs(lr.x) > 1e-6f || Mathf.Abs(lr.y) > 1e-6f || Mathf.Abs(lr.z) > 1e-6f || Mathf.Abs(lr.w - 1f) > 1e-6f)
                        parts.Add($"\"rotation\":[{F(lr.x)},{F(lr.y)},{F(lr.z)},{F(lr.w)}]");
                    if (Mathf.Abs(ls.x - 1f) > 1e-6f || Mathf.Abs(ls.y - 1f) > 1e-6f || Mathf.Abs(ls.z - 1f) > 1e-6f)
                        parts.Add($"\"scale\":[{F(ls.x)},{F(ls.y)},{F(ls.z)}]");
                    nodesJson.Add("{" + string.Join(",", parts) + "}");
                }

                // ----------------------------------------------------------------
                // 3. Export each SkinnedMeshRenderer with its own glTF skin
                //    attached to a scene-root node (glTF 2.0 §5.22 compliant)
                // ----------------------------------------------------------------
                stage = "skinned-meshes";
                foreach (var smr in skinned)
                {
                    var mesh = smr.sharedMesh;
                    var bones = smr.bones;
                    var binds = mesh.bindposes ?? Array.Empty<Matrix4x4>();

                    var joints = new List<int>();
                    var ibms = new List<Matrix4x4>();
                    int[] localToSkin = null;

                    if (bones != null && bones.Length > 0)
                    {
                        localToSkin = new int[bones.Length];
                        for (int b = 0; b < bones.Length; b++)
                        {
                            var bone = bones[b];
                            int jNode = (bone != null && nodeIndex.TryGetValue(bone, out int found)) ? found : 0;
                            localToSkin[b] = joints.Count;
                            joints.Add(jNode);
                            Matrix4x4 bp = b < binds.Length ? binds[b] : Matrix4x4.identity;
                            ibms.Add(ConvertMatrix(bp));
                        }
                    }

                    int meshIdx = -1;
                    bool usedBakedFallback = false;
                    if (mesh.isReadable)
                    {
                        meshIdx = AppendGltfMesh(
                            mesh, smr.sharedMaterials, bones, localToSkin,
                            bin, bufferViews, accessors, meshesJson, matToIndex);
                    }
                    else
                    {
                        // Fallback for non-readable GPU-only meshes: bake in smr local space and attach
                        // to smr's transform node so geometry is still exported accurately.
                        var baked = new Mesh { name = mesh.name };
                        try
                        {
                            smr.BakeMesh(baked, true);
                            meshIdx = AppendGltfMesh(
                                baked, smr.sharedMaterials, null, null,
                                bin, bufferViews, accessors, meshesJson, matToIndex);
                            usedBakedFallback = meshIdx >= 0;
                        }
                        finally
                        {
                            UnityEngine.Object.DestroyImmediate(baked);
                        }
                    }
                    if (meshIdx < 0) continue;

                    if (usedBakedFallback && nodeIndex.TryGetValue(smr.transform, out int smrNodeIdx))
                    {
                        int bakedNodeIdx = nodesJson.Count;
                        nodesJson.Add($"{{\"name\":\"{Escape(smr.name)}_baked\",\"mesh\":{meshIdx}}}");
                        string parentJson = nodesJson[smrNodeIdx];
                        int cAt = parentJson.IndexOf("\"children\":[", StringComparison.Ordinal);
                        if (cAt >= 0)
                        {
                            int endBracket = parentJson.IndexOf(']', cAt);
                            nodesJson[smrNodeIdx] = parentJson.Insert(endBracket, "," + bakedNodeIdx);
                        }
                        else
                        {
                            nodesJson[smrNodeIdx] = parentJson.Insert(parentJson.Length - 1, $",\"children\":[{bakedNodeIdx}]");
                        }
                        continue;
                    }

                    int skinIdx = -1;
                    if (joints.Count > 0)
                    {
                        int ibmBv = AddBufferView(bin, bufferViews, WriteMatrices(ibms), 0);
                        int ibmAcc = AddAccessor(accessors, ibmBv, 5126, joints.Count, "MAT4");
                        skinIdx = skinsJson.Count;
                        skinsJson.Add($"{{\"name\":\"{Escape(smr.name)}_skin\",\"joints\":[{string.Join(",", joints)}],\"inverseBindMatrices\":{ibmAcc}}}");
                    }

                    // glTF 2.0 §5.22: skinned mesh nodes must sit at scene root with identity transform.
                    int meshNodeIdx = nodesJson.Count;
                    string skinField = skinIdx >= 0 ? $",\"skin\":{skinIdx}" : "";
                    nodesJson.Add($"{{\"name\":\"{Escape(smr.name)}_mesh\",\"mesh\":{meshIdx}{skinField}}}");
                    sceneRootNodes.Add(meshNodeIdx);
                }

                // Pad BIN payload to 4-byte boundary (required for both .bin and GLB chunk)
                while ((bin.Length & 3) != 0) bin.WriteByte(0);
                byte[] binBytes = bin.ToArray();

                // ----------------------------------------------------------------
                // 4. Assemble JSON document (and GLB binary envelope when requested)
                // ----------------------------------------------------------------
                stage = "write";
                string safeStem = Sanitize(stem);
                var gltf = new StringBuilder();
                gltf.Append("{\n  \"asset\": {\"version\": \"2.0\", \"generator\": \"CGSSViewer\"},\n");
                gltf.Append($"  \"scene\": 0,\n  \"scenes\": [{{\"nodes\": [{string.Join(",", sceneRootNodes)}]}}],\n");
                gltf.Append($"  \"nodes\": [{string.Join(",", nodesJson)}],\n");
                if (skinsJson.Count > 0)
                    gltf.Append($"  \"skins\": [{string.Join(",", skinsJson)}],\n");
                gltf.Append($"  \"meshes\": [{string.Join(",", meshesJson)}],\n");
                if (materialsJson.Count > 0)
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
                    int binChunkLen = binBytes.Length;
                    uint totalLen = (uint)(12 + 8 + jsonChunkLen + 8 + binChunkLen);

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
                        for (int p = 0; p < jsonPad; p++) bw.Write((byte)0x20); // space padding per glTF 2.0 spec

                        bw.Write((uint)binChunkLen);
                        bw.Write(GlbChunkBin);
                        bw.Write(binBytes);
                    }
                }
                else
                {
                    outPath = Path.Combine(outDir, safeStem + ".gltf");
                    File.WriteAllText(outPath, gltf.ToString(), new UTF8Encoding(false));
                }

                Debug.Log($"[export] wrote {outPath} ({meshesJson.Count} meshes, {skinsJson.Count} skins, {imagesJson.Count} textures)");
                return true;
            }
            catch (Exception e)
            {
                error = $"[{stage}] {e.GetType().Name}: {e.Message}";
                Debug.LogError("[export] " + error);
                return false;
            }
        }

        static int AppendGltfMesh(Mesh mesh, Material[] sharedMaterials, Transform[] bones, int[] localToSkin,
                                  MemoryStream bin, List<string> bufferViews, List<string> accessors,
                                  List<string> meshesJson, Dictionary<Material, int> matToIndex)
        {
            if (mesh == null || mesh.vertexCount == 0) return -1;
            var verts = mesh.vertices;
            if (verts == null || verts.Length == 0) return -1;

            int vc = verts.Length;
            var norms = mesh.normals;
            var uvs = mesh.uv;
            var weights = mesh.boneWeights;

            // Convert positions to right-handed (-x, y, z) and compute exact min/max
            var convVerts = new Vector3[vc];
            Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < vc; i++)
            {
                Vector3 p = ConvertPos(SanitizeVec3(verts[i]));
                convVerts[i] = p;
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }

            int posBv = AddBufferView(bin, bufferViews, WriteVec3(convVerts), 34962);
            int posAcc = AddAccessor(accessors, posBv, 5126, vc, "VEC3", min, max);

            int normAcc = -1;
            if (norms != null && norms.Length == vc)
            {
                var convNorms = new Vector3[vc];
                for (int i = 0; i < vc; i++)
                    convNorms[i] = ConvertNormal(norms[i]);
                int nbv = AddBufferView(bin, bufferViews, WriteVec3(convNorms), 34962);
                normAcc = AddAccessor(accessors, nbv, 5126, vc, "VEC3");
            }

            int uvAcc = -1;
            if (uvs != null && uvs.Length == vc)
            {
                var convUvs = new Vector2[vc];
                for (int i = 0; i < vc; i++)
                {
                    Vector2 uv = uvs[i];
                    float u = float.IsNaN(uv.x) || float.IsInfinity(uv.x) ? 0f : uv.x;
                    float v = float.IsNaN(uv.y) || float.IsInfinity(uv.y) ? 0f : uv.y;
                    convUvs[i] = new Vector2(u, 1f - v); // Unity bottom-left -> glTF top-left
                }
                int ubv = AddBufferView(bin, bufferViews, WriteVec2(convUvs), 34962);
                uvAcc = AddAccessor(accessors, ubv, 5126, vc, "VEC2");
            }

            int jntAcc = -1, wtAcc = -1;
            if (weights != null && weights.Length == vc && bones != null && bones.Length > 0 && localToSkin != null)
            {
                var jBytes = new byte[vc * 8];
                var wBytes = new byte[vc * 16];
                for (int i = 0; i < vc; i++)
                {
                    var bw = weights[i];
                    float w0 = Mathf.Max(0f, bw.weight0);
                    float w1 = Mathf.Max(0f, bw.weight1);
                    float w2 = Mathf.Max(0f, bw.weight2);
                    float w3 = Mathf.Max(0f, bw.weight3);
                    ushort j0 = w0 > 0f ? MapLocalBone(bw.boneIndex0, localToSkin) : (ushort)0;
                    ushort j1 = w1 > 0f ? MapLocalBone(bw.boneIndex1, localToSkin) : (ushort)0;
                    ushort j2 = w2 > 0f ? MapLocalBone(bw.boneIndex2, localToSkin) : (ushort)0;
                    ushort j3 = w3 > 0f ? MapLocalBone(bw.boneIndex3, localToSkin) : (ushort)0;

                    float sum = w0 + w1 + w2 + w3;
                    if (sum > 1e-6f)
                    {
                        float inv = 1f / sum;
                        w0 *= inv; w1 *= inv; w2 *= inv; w3 *= inv;
                    }
                    else
                    {
                        w0 = 1f; w1 = w2 = w3 = 0f;
                        j0 = j1 = j2 = j3 = 0;
                    }

                    WriteU16(jBytes, i * 8 + 0, j0);
                    WriteU16(jBytes, i * 8 + 2, j1);
                    WriteU16(jBytes, i * 8 + 4, j2);
                    WriteU16(jBytes, i * 8 + 6, j3);
                    WriteF32(wBytes, i * 16 + 0, w0);
                    WriteF32(wBytes, i * 16 + 4, w1);
                    WriteF32(wBytes, i * 16 + 8, w2);
                    WriteF32(wBytes, i * 16 + 12, w3);
                }
                jntAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, jBytes, 34962), 5123, vc, "VEC4");
                wtAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, wBytes, 34962), 5126, vc, "VEC4");
            }

            var prims = new List<string>();
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
            {
                var tris = mesh.GetTriangles(sub);
                if (tris == null || tris.Length < 3) continue;

                // Flip winding (i0, i1, i2) -> (i0, i2, i1) to match X-reflection
                var flipped = new int[tris.Length];
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    flipped[t] = tris[t];
                    flipped[t + 1] = tris[t + 2];
                    flipped[t + 2] = tris[t + 1];
                }

                int idxBv = AddBufferView(bin, bufferViews, WriteU32(flipped), 34963);
                int idxAcc = AddAccessor(accessors, idxBv, 5125, flipped.Length, "SCALAR");
                var attrs = new List<string> { $"\"POSITION\":{posAcc}" };
                if (normAcc >= 0) attrs.Add($"\"NORMAL\":{normAcc}");
                if (uvAcc >= 0) attrs.Add($"\"TEXCOORD_0\":{uvAcc}");
                if (jntAcc >= 0) attrs.Add($"\"JOINTS_0\":{jntAcc}");
                if (wtAcc >= 0) attrs.Add($"\"WEIGHTS_0\":{wtAcc}");

                int matIdx = (sharedMaterials != null && sub < sharedMaterials.Length && sharedMaterials[sub] != null &&
                              matToIndex.TryGetValue(sharedMaterials[sub], out int mi)) ? mi : 0;
                prims.Add($"{{\"attributes\":{{{string.Join(",", attrs)}}},\"indices\":{idxAcc},\"material\":{matIdx}}}");
            }

            if (prims.Count == 0) return -1;
            int meshIdx = meshesJson.Count;
            meshesJson.Add($"{{\"name\":\"{Escape(mesh.name)}\",\"primitives\":[{string.Join(",", prims)}]}}");
            return meshIdx;
        }

        // ====================================================================
        // Posed / World-Aligned Baked Mesh Collector (used by FBX 7.4 & OBJ)
        // ====================================================================

        sealed class BakedPart
        {
            public string Name;
            public Vector3[] Vertices;
            public Vector3[] Normals;
            public Vector2[] Uvs;
            public List<int[]> SubTriangles;
            public List<int> SubMaterials;
        }

        sealed class ExportedMaterial
        {
            public string Name;
            public string TextureFile;
        }

        static List<BakedPart> CollectBakedParts(GameObject root, string outDir, out List<ExportedMaterial> materials)
        {
            var matList = new List<ExportedMaterial>();
            materials = matList;
            var parts = new List<BakedPart>();
            var matToIdx = new Dictionary<Material, int>();
            var texToFile = new Dictionary<Texture, string>();
            var usedTexNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usedMatNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int RegisterMat(Material mat)
            {
                if (mat == null)
                {
                    if (matList.Count == 0)
                        matList.Add(new ExportedMaterial { Name = "default" });
                    return 0;
                }
                if (matToIdx.TryGetValue(mat, out int existing)) return existing;

                string texFile = null;
                if (mat.mainTexture != null)
                {
                    if (!texToFile.TryGetValue(mat.mainTexture, out texFile))
                    {
                        byte[] png = EncodeTextureToPng(mat.mainTexture);
                        if (png != null && png.Length > 0)
                        {
                            texFile = UniquePngName(mat.mainTexture.name, texToFile.Count, usedTexNames);
                            File.WriteAllBytes(Path.Combine(outDir, texFile), png);
                            texToFile[mat.mainTexture] = texFile;
                        }
                    }
                }

                int idx = matList.Count;
                string texHint = !string.IsNullOrEmpty(texFile) ? Path.GetFileNameWithoutExtension(texFile) : null;
                matList.Add(new ExportedMaterial
                {
                    Name = UniqueMatName(mat.name, texHint, idx, usedMatNames),
                    TextureFile = texFile,
                });
                matToIdx[mat] = idx;
                return idx;
            }

            // World-to-centered-root frame (removes stage offset/yaw while preserving height scale!)
            Matrix4x4 invRootNoScale = Matrix4x4.TRS(root.transform.position, root.transform.rotation, Vector3.one).inverse;

            var skinned = root.GetComponentsInChildren<SkinnedMeshRenderer>(false)
                .Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy &&
                            r.sharedMesh != null && r.sharedMesh.vertexCount > 0)
                .ToList();

            foreach (var smr in skinned)
            {
                var baked = new Mesh();
                try
                {
                    smr.BakeMesh(baked, true);
                    // BakeMesh(baked, true) outputs vertices in smr.transform's local space (with
                    // lossyScale divided out), so localToWorldMatrix restores true scaled world pose.
                    Matrix4x4 toRoot = invRootNoScale * smr.transform.localToWorldMatrix;
                    var part = BuildBakedPart(smr.name, baked, smr.sharedMaterials, toRoot, RegisterMat);
                    if (part != null) parts.Add(part);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(baked);
                }
            }

            var statics = root.GetComponentsInChildren<MeshRenderer>(false)
                .Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy)
                .ToList();

            foreach (var mr in statics)
            {
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
                Matrix4x4 toRoot = invRootNoScale * mr.transform.localToWorldMatrix;
                var part = BuildBakedPart(mr.name, mf.sharedMesh, mr.sharedMaterials, toRoot, RegisterMat);
                if (part != null) parts.Add(part);
            }

            if (materials.Count == 0)
                materials.Add(new ExportedMaterial { Name = "default", TextureFile = null });

            return parts;
        }

        static BakedPart BuildBakedPart(string name, Mesh mesh, Material[] sharedMats, Matrix4x4 toRoot,
                                        Func<Material, int> registerMat)
        {
            var rawVerts = mesh.vertices;
            if (rawVerts == null || rawVerts.Length == 0) return null;

            int vc = rawVerts.Length;
            var rawNorms = mesh.normals;
            var rawUvs = mesh.uv;
            var verts = new Vector3[vc];
            var norms = new Vector3[vc];
            var uvs = new Vector2[vc];

            Matrix4x4 normalMat = toRoot.inverse.transpose;
            for (int i = 0; i < vc; i++)
            {
                verts[i] = ConvertPos(toRoot.MultiplyPoint3x4(SanitizeVec3(rawVerts[i])));
                Vector3 n = (rawNorms != null && rawNorms.Length == vc) ? rawNorms[i] : Vector3.up;
                norms[i] = ConvertNormal(normalMat.MultiplyVector(n));
                if (rawUvs != null && rawUvs.Length == vc)
                {
                    Vector2 uv = rawUvs[i];
                    uvs[i] = new Vector2(
                        float.IsNaN(uv.x) || float.IsInfinity(uv.x) ? 0f : uv.x,
                        float.IsNaN(uv.y) || float.IsInfinity(uv.y) ? 0f : uv.y);
                }
            }

            var subTris = new List<int[]>();
            var subMats = new List<int>();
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
                subTris.Add(flipped);
                Material mat = sharedMats != null && sub < sharedMats.Length ? sharedMats[sub] : null;
                subMats.Add(registerMat(mat));
            }

            if (subTris.Count == 0) return null;
            return new BakedPart
            {
                Name = string.IsNullOrEmpty(name) ? "mesh" : name,
                Vertices = verts,
                Normals = norms,
                Uvs = uvs,
                SubTriangles = subTris,
                SubMaterials = subMats,
            };
        }

        // ====================================================================
        // Complete ASCII FBX 7.4 Exporter (Vertices, Normals, UVs, Materials, Textures)
        // ====================================================================

        public static bool ExportFbxAscii(GameObject root, string outDir, string stem, out string outPath, out string error)
        {
            outPath = null;
            error = null;
            try
            {
                if (root == null) { error = "no model loaded"; return false; }
                Directory.CreateDirectory(outDir);

                var parts = CollectBakedParts(root, outDir, out var materials);
                if (parts.Count == 0) { error = "no visible mesh renderers on root"; return false; }

                int texCount = materials.Count(m => !string.IsNullOrEmpty(m.TextureFile));
                var sb = new StringBuilder(1 << 18);
                sb.AppendLine("; FBX 7.4.0 project file");
                sb.AppendLine("; Exported by CGSSViewer (Right-Handed Y-Up, meters)");
                sb.AppendLine("FBXHeaderExtension:  {");
                sb.AppendLine("\tFBXHeaderVersion: 1003");
                sb.AppendLine("\tFBXVersion: 7400");
                sb.AppendLine("\tCreator: \"CGSSViewer\"");
                sb.AppendLine("}");
                sb.AppendLine("GlobalSettings:  {");
                sb.AppendLine("\tVersion: 1000");
                sb.AppendLine("\tProperties70:  {");
                sb.AppendLine("\t\tP: \"UpAxis\", \"int\", \"Integer\", \"\",1");
                sb.AppendLine("\t\tP: \"UpAxisSign\", \"int\", \"Integer\", \"\",1");
                sb.AppendLine("\t\tP: \"FrontAxis\", \"int\", \"Integer\", \"\",2");
                sb.AppendLine("\t\tP: \"FrontAxisSign\", \"int\", \"Integer\", \"\",1");
                sb.AppendLine("\t\tP: \"CoordAxis\", \"int\", \"Integer\", \"\",0");
                sb.AppendLine("\t\tP: \"CoordAxisSign\", \"int\", \"Integer\", \"\",1");
                sb.AppendLine("\t\tP: \"UnitScaleFactor\", \"double\", \"Number\", \"\",100");
                sb.AppendLine("\t}");
                sb.AppendLine("}");

                sb.AppendLine("Definitions:  {");
                sb.AppendLine("\tVersion: 100");
                sb.AppendLine($"\tCount: {1 + parts.Count * 2 + materials.Count + texCount * 2}");
                sb.AppendLine("\tObjectType: \"GlobalSettings\" { Count: 1 }");
                sb.AppendLine($"\tObjectType: \"Geometry\" {{ Count: {parts.Count} }}");
                sb.AppendLine($"\tObjectType: \"Model\" {{ Count: {parts.Count} }}");
                sb.AppendLine($"\tObjectType: \"Material\" {{ Count: {materials.Count} }}");
                if (texCount > 0)
                {
                    sb.AppendLine($"\tObjectType: \"Texture\" {{ Count: {texCount} }}");
                    sb.AppendLine($"\tObjectType: \"Video\" {{ Count: {texCount} }}");
                }
                sb.AppendLine("}");

                sb.AppendLine("Objects:  {");
                long nextId = 100000;
                var connections = new List<string>();
                var matIds = new long[materials.Count];

                for (int m = 0; m < materials.Count; m++)
                {
                    var mat = materials[m];
                    long matId = nextId++;
                    matIds[m] = matId;
                    sb.AppendLine($"\tMaterial: {matId}, \"Material::{Escape(mat.Name)}\", \"\" {{");
                    sb.AppendLine("\t\tVersion: 102");
                    sb.AppendLine("\t\tShadingModel: \"phong\"");
                    sb.AppendLine("\t\tProperties70:  {");
                    sb.AppendLine("\t\t\tP: \"DiffuseColor\", \"Color\", \"\", \"A\",1,1,1");
                    sb.AppendLine("\t\t\tP: \"SpecularFactor\", \"Number\", \"\", \"A\",0.1");
                    sb.AppendLine("\t\t}");
                    sb.AppendLine("\t}");

                    if (!string.IsNullOrEmpty(mat.TextureFile))
                    {
                        long texId = nextId++;
                        long vidId = nextId++;
                        string escTex = Escape(mat.TextureFile);
                        sb.AppendLine($"\tVideo: {vidId}, \"Video::{escTex}\", \"Clip\" {{");
                        sb.AppendLine("\t\tType: \"Clip\"");
                        sb.AppendLine($"\t\tFileName: \"{escTex}\"");
                        sb.AppendLine($"\t\tRelativeFilename: \"{escTex}\"");
                        sb.AppendLine("\t}");
                        sb.AppendLine($"\tTexture: {texId}, \"Texture::{escTex}\", \"\" {{");
                        sb.AppendLine("\t\tType: \"TextureVideoClip\"");
                        sb.AppendLine("\t\tVersion: 202");
                        sb.AppendLine($"\t\tTextureName: \"Texture::{escTex}\"");
                        sb.AppendLine($"\t\tFileName: \"{escTex}\"");
                        sb.AppendLine($"\t\tRelativeFilename: \"{escTex}\"");
                        sb.AppendLine("\t}");
                        connections.Add($"\tC: \"OO\",{vidId},{texId}");
                        connections.Add($"\tC: \"OP\",{texId},{matId}, \"DiffuseColor\"");
                    }
                }

                foreach (var part in parts)
                {
                    long geoId = nextId++;
                    long modelId = nextId++;
                    var verts = part.Vertices;
                    var norms = part.Normals;
                    var uvs = part.Uvs;

                    int totalTriIndices = 0;
                    var polyMatLocal = new List<int>();
                    var usedLocalMats = new List<int>();
                    var globalToLocalMat = new Dictionary<int, int>();

                    for (int s = 0; s < part.SubTriangles.Count; s++)
                    {
                        int gm = part.SubMaterials[s];
                        if (!globalToLocalMat.TryGetValue(gm, out int lm))
                        {
                            lm = usedLocalMats.Count;
                            usedLocalMats.Add(gm);
                            globalToLocalMat[gm] = lm;
                        }
                        int triCount = part.SubTriangles[s].Length / 3;
                        totalTriIndices += triCount * 3;
                        for (int k = 0; k < triCount; k++) polyMatLocal.Add(lm);
                    }

                    sb.AppendLine($"\tGeometry: {geoId}, \"Geometry::{Escape(part.Name)}\", \"Mesh\" {{");
                    sb.AppendLine("\t\tGeometryVersion: 124");

                    // Vertices
                    sb.Append($"\t\tVertices: *{verts.Length * 3} {{\n\t\t\ta: ");
                    for (int i = 0; i < verts.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append($"{F(verts[i].x)},{F(verts[i].y)},{F(verts[i].z)}");
                    }
                    sb.AppendLine("\n\t\t}");

                    // PolygonVertexIndex
                    sb.Append($"\t\tPolygonVertexIndex: *{totalTriIndices} {{\n\t\t\ta: ");
                    bool firstTri = true;
                    for (int s = 0; s < part.SubTriangles.Count; s++)
                    {
                        var tris = part.SubTriangles[s];
                        for (int i = 0; i + 2 < tris.Length; i += 3)
                        {
                            if (!firstTri) sb.Append(',');
                            firstTri = false;
                            sb.Append($"{tris[i]},{tris[i + 1]},{-tris[i + 2] - 1}");
                        }
                    }
                    sb.AppendLine("\n\t\t}");

                    // LayerElementNormal
                    sb.AppendLine("\t\tLayerElementNormal: 0 {");
                    sb.AppendLine("\t\t\tVersion: 101");
                    sb.AppendLine("\t\t\tName: \"\"");
                    sb.AppendLine("\t\t\tMappingInformationType: \"ByVertice\"");
                    sb.AppendLine("\t\t\tReferenceInformationType: \"Direct\"");
                    sb.Append($"\t\t\tNormals: *{norms.Length * 3} {{\n\t\t\t\ta: ");
                    for (int i = 0; i < norms.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append($"{F(norms[i].x)},{F(norms[i].y)},{F(norms[i].z)}");
                    }
                    sb.AppendLine("\n\t\t\t}");
                    sb.AppendLine("\t\t}");

                    // LayerElementUV
                    sb.AppendLine("\t\tLayerElementUV: 0 {");
                    sb.AppendLine("\t\t\tVersion: 101");
                    sb.AppendLine("\t\t\tName: \"UVMap\"");
                    sb.AppendLine("\t\t\tMappingInformationType: \"ByVertice\"");
                    sb.AppendLine("\t\t\tReferenceInformationType: \"Direct\"");
                    sb.Append($"\t\t\tUV: *{uvs.Length * 2} {{\n\t\t\t\ta: ");
                    for (int i = 0; i < uvs.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append($"{F(uvs[i].x)},{F(uvs[i].y)}");
                    }
                    sb.AppendLine("\n\t\t\t}");
                    sb.AppendLine("\t\t}");

                    // LayerElementMaterial
                    sb.AppendLine("\t\tLayerElementMaterial: 0 {");
                    sb.AppendLine("\t\t\tVersion: 101");
                    sb.AppendLine("\t\t\tName: \"\"");
                    sb.AppendLine("\t\t\tMappingInformationType: \"ByPolygon\"");
                    sb.AppendLine("\t\t\tReferenceInformationType: \"IndexToDirect\"");
                    sb.Append($"\t\t\tMaterials: *{polyMatLocal.Count} {{\n\t\t\t\ta: ");
                    for (int i = 0; i < polyMatLocal.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(polyMatLocal[i]);
                    }
                    sb.AppendLine("\n\t\t\t}");
                    sb.AppendLine("\t\t}");

                    // Layer 0 binds Normal, UV, Material
                    sb.AppendLine("\t\tLayer: 0 {");
                    sb.AppendLine("\t\t\tVersion: 100");
                    sb.AppendLine("\t\t\tLayerElement:  { Type: \"LayerElementNormal\" TypedIndex: 0 }");
                    sb.AppendLine("\t\t\tLayerElement:  { Type: \"LayerElementUV\" TypedIndex: 0 }");
                    sb.AppendLine("\t\t\tLayerElement:  { Type: \"LayerElementMaterial\" TypedIndex: 0 }");
                    sb.AppendLine("\t\t}");
                    sb.AppendLine("\t}");

                    sb.AppendLine($"\tModel: {modelId}, \"Model::{Escape(part.Name)}\", \"Mesh\" {{");
                    sb.AppendLine("\t\tVersion: 232");
                    sb.AppendLine("\t\tShading: T");
                    sb.AppendLine("\t\tCulling: \"CullingOff\"");
                    sb.AppendLine("\t}");

                    connections.Add($"\tC: \"OO\",{geoId},{modelId}");
                    connections.Add($"\tC: \"OO\",{modelId},0");
                    foreach (int gm in usedLocalMats)
                        connections.Add($"\tC: \"OO\",{matIds[gm]},{modelId}");
                }

                sb.AppendLine("}");
                sb.AppendLine("Connections:  {");
                foreach (var c in connections) sb.AppendLine(c);
                sb.AppendLine("}");

                outPath = Path.Combine(outDir, Sanitize(stem) + ".fbx");
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
                Debug.Log($"[export] wrote {outPath} ({parts.Count} meshes, {materials.Count} materials)");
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
        // Wavefront OBJ + MTL Exporter (Universal Posed Mesh + Textures)
        // ====================================================================

        public static bool ExportObj(GameObject root, string outDir, string stem, out string outPath, out string error)
        {
            outPath = null;
            error = null;
            try
            {
                if (root == null) { error = "no model loaded"; return false; }
                Directory.CreateDirectory(outDir);

                var parts = CollectBakedParts(root, outDir, out var materials);
                if (parts.Count == 0) { error = "no visible mesh renderers on root"; return false; }

                string safeStem = Sanitize(stem);
                string mtlFile = safeStem + ".mtl";
                var mtl = new StringBuilder();
                mtl.AppendLine("# Exported by CGSSViewer");
                foreach (var m in materials)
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
                foreach (var part in parts)
                {
                    obj.AppendLine($"o {SanitizeObjToken(part.Name)}");
                    for (int i = 0; i < part.Vertices.Length; i++)
                    {
                        var v = part.Vertices[i];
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
                        var mat = materials[part.SubMaterials[s]];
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
                    baseIndex += part.Vertices.Length;
                }

                outPath = Path.Combine(outDir, safeStem + ".obj");
                File.WriteAllText(outPath, obj.ToString(), new UTF8Encoding(false));
                Debug.Log($"[export] wrote {outPath} ({parts.Count} meshes, {materials.Count} materials)");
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
        // Helpers: Coordinate Conversion, Safe Texture Readback, Binary Packing
        // ====================================================================

        static Vector3 ConvertPos(Vector3 p) => new Vector3(-p.x, p.y, p.z);

        static Vector3 ConvertNormal(Vector3 n)
        {
            n = SanitizeVec3(n);
            var r = new Vector3(-n.x, n.y, n.z);
            float sq = r.sqrMagnitude;
            return sq > 1e-10f ? r / Mathf.Sqrt(sq) : Vector3.up;
        }

        static Quaternion ConvertRot(Quaternion q)
        {
            var r = new Quaternion(q.x, -q.y, -q.z, q.w);
            float mag = Mathf.Sqrt(r.x * r.x + r.y * r.y + r.z * r.z + r.w * r.w);
            if (mag < 1e-8f || float.IsNaN(mag)) return Quaternion.identity;
            float inv = 1f / mag;
            return new Quaternion(r.x * inv, r.y * inv, r.z * inv, r.w * inv);
        }

        /// <summary>Applies S * m * S where S = diag(-1, 1, 1).</summary>
        static Matrix4x4 ConvertMatrix(Matrix4x4 m)
        {
            m.m01 = -m.m01; m.m02 = -m.m02; m.m03 = -m.m03;
            m.m10 = -m.m10; m.m20 = -m.m20; m.m30 = -m.m30;
            return m;
        }

        static Vector3 SanitizeVec3(Vector3 v) => new Vector3(
            float.IsNaN(v.x) || float.IsInfinity(v.x) ? 0f : v.x,
            float.IsNaN(v.y) || float.IsInfinity(v.y) ? 0f : v.y,
            float.IsNaN(v.z) || float.IsInfinity(v.z) ? 0f : v.z);

        static ushort MapLocalBone(int localIdx, int[] localToSkin)
        {
            if (localToSkin == null || localIdx < 0 || localIdx >= localToSkin.Length) return 0;
            return (ushort)localToSkin[localIdx];
        }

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
