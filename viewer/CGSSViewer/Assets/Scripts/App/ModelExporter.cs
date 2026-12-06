using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace CGSSViewer.App
{
    /// <summary>
    /// Exports an assembled 3D character (meshes, skeleton hierarchy, skin weights,
    /// inverse bindposes, materials, and PNG textures) to glTF 2.0 or ASCII FBX 7.4.
    /// </summary>
    public static class ModelExporter
    {
        public static bool ExportGltf(GameObject root, string outDir, string stem, out string outPath, out string error)
        {
            outPath = null;
            error = null;
            try
            {
                return ExportGltfCore(root, outDir, stem, out outPath, out error);
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
                Debug.LogException(e);
                return false;
            }
        }

        static bool ExportGltfCore(GameObject root, string outDir, string stem, out string outPath, out string error)
        {
            outPath = null;
            error = null;
            string stage = "start";
            try
            {
            if (root == null) { error = "no model loaded"; return false; }

            Directory.CreateDirectory(outDir);
            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(false);
            if (renderers.Length == 0) { error = "no SkinnedMeshRenderer on root"; return false; }

            // Collect unique bones + node hierarchy
            var allTransforms = root.GetComponentsInChildren<Transform>(true);
            var nodeIndex = new Dictionary<Transform, int>(allTransforms.Length);
            for (int i = 0; i < allTransforms.Length; i++) nodeIndex[allTransforms[i]] = i;

            var bin = new MemoryStream();
            var bufferViews = new List<string>();
            var accessors = new List<string>();
            var meshesJson = new List<string>();
            var materialsJson = new List<string>();
            var texturesJson = new List<string>();
            var imagesJson = new List<string>();
            var nodesJson = new List<string>();
            var skinJoints = new List<int>();
            var skinBindMatrices = new List<Matrix4x4>();
            var boneToSkinIdx = new Dictionary<Transform, int>();

            stage = "materials";
            // Export textures & materials
            var matToIndex = new Dictionary<Material, int>();
            foreach (var smr in renderers)
            {
                foreach (var mat in smr.sharedMaterials)
                {
                    if (mat == null || matToIndex.ContainsKey(mat)) continue;
                    int matIdx = materialsJson.Count;
                    matToIndex[mat] = matIdx;
                    var tex = mat.mainTexture as Texture2D;
                    if (tex != null)
                    {
                        string texFile = Sanitize(tex.name ?? $"tex_{imagesJson.Count}") + ".png";
                        File.WriteAllBytes(Path.Combine(outDir, texFile), tex.EncodeToPNG());
                        int imgIdx = imagesJson.Count;
                        imagesJson.Add($"{{\"uri\":\"{Escape(texFile)}\"}}");
                        int texIdx = texturesJson.Count;
                        texturesJson.Add($"{{\"source\":{imgIdx}}}");
                        materialsJson.Add(
                            $"{{\"name\":\"{Escape(mat.name)}\",\"pbrMetallicRoughness\":{{\"baseColorTexture\":{{\"index\":{texIdx}}},\"metallicFactor\":0,\"roughnessFactor\":0.9}}}}");
                    }
                    else
                    {
                        materialsJson.Add($"{{\"name\":\"{Escape(mat.name)}\"}}");
                    }
                }
            }

            stage = "bones";
            // Build combined skin joints across all SkinnedMeshRenderers
            foreach (var smr in renderers)
            {
                if (smr.bones == null || smr.sharedMesh == null) continue;
                var binds = smr.sharedMesh.bindposes ?? Array.Empty<Matrix4x4>();
                for (int b = 0; b < smr.bones.Length; b++)
                {
                    var bone = smr.bones[b];
                    if (bone == null || boneToSkinIdx.ContainsKey(bone)) continue;
                    if (!nodeIndex.TryGetValue(bone, out int nIdx)) continue;
                    boneToSkinIdx[bone] = skinJoints.Count;
                    skinJoints.Add(nIdx);
                    skinBindMatrices.Add(b < binds.Length ? binds[b] : Matrix4x4.identity);
                }
            }

            int ibmAccessor = -1;
            if (skinJoints.Count > 0)
            {
                int bv = AddBufferView(bin, bufferViews, WriteMatrices(skinBindMatrices), 0);
                ibmAccessor = AddAccessor(accessors, bv, 5126, skinJoints.Count, "MAT4");
            }

            stage = "meshes";
            // Export meshes
            var meshNodeIndices = new List<int>();
            foreach (var smr in renderers)
            {
                var mesh = smr.sharedMesh;
                if (mesh == null || mesh.vertexCount == 0) continue;

                var verts = mesh.vertices;
                if (verts == null || verts.Length == 0) continue;
                var norms = mesh.normals;
                var uvs = mesh.uv;
                var weights = mesh.boneWeights;
                int vc = verts.Length;

                Vector3 min = verts[0], max = verts[0];
                for (int i = 1; i < vc; i++)
                {
                    min = Vector3.Min(min, verts[i]);
                    max = Vector3.Max(max, verts[i]);
                }

                int posBv = AddBufferView(bin, bufferViews, WriteVec3(verts), 34962);
                int posAcc = AddAccessor(accessors, posBv, 5126, vc, "VEC3", min, max);

                int normAcc = -1;
                if (norms != null && norms.Length == vc)
                {
                    int nbv = AddBufferView(bin, bufferViews, WriteVec3(norms), 34962);
                    normAcc = AddAccessor(accessors, nbv, 5126, vc, "VEC3");
                }

                int uvAcc = -1;
                if (uvs != null && uvs.Length == vc)
                {
                    int ubv = AddBufferView(bin, bufferViews, WriteVec2(uvs), 34962);
                    uvAcc = AddAccessor(accessors, ubv, 5126, vc, "VEC2");
                }

                int jntAcc = -1, wtAcc = -1;
                if (weights != null && weights.Length == vc && smr.bones != null && smr.bones.Length > 0)
                {
                    var jBytes = new byte[vc * 8];
                    var wBytes = new byte[vc * 16];
                    for (int i = 0; i < vc; i++)
                    {
                        var bw = weights[i];
                        ushort j0 = MapBone(smr.bones, bw.boneIndex0, boneToSkinIdx);
                        ushort j1 = MapBone(smr.bones, bw.boneIndex1, boneToSkinIdx);
                        ushort j2 = MapBone(smr.bones, bw.boneIndex2, boneToSkinIdx);
                        ushort j3 = MapBone(smr.bones, bw.boneIndex3, boneToSkinIdx);
                        WriteU16(jBytes, i * 8 + 0, j0);
                        WriteU16(jBytes, i * 8 + 2, j1);
                        WriteU16(jBytes, i * 8 + 4, j2);
                        WriteU16(jBytes, i * 8 + 6, j3);
                        WriteF32(wBytes, i * 16 + 0, bw.weight0);
                        WriteF32(wBytes, i * 16 + 4, bw.weight1);
                        WriteF32(wBytes, i * 16 + 8, bw.weight2);
                        WriteF32(wBytes, i * 16 + 12, bw.weight3);
                    }
                    jntAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, jBytes, 34962), 5123, vc, "VEC4");
                    wtAcc = AddAccessor(accessors, AddBufferView(bin, bufferViews, wBytes, 34962), 5126, vc, "VEC4");
                }

                var prims = new List<string>();
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    var tris = mesh.GetTriangles(sub);
                    int idxBv = AddBufferView(bin, bufferViews, WriteU32(tris), 34963);
                    int idxAcc = AddAccessor(accessors, idxBv, 5125, tris.Length, "SCALAR");
                    var attrs = new List<string> { $"\"POSITION\":{posAcc}" };
                    if (normAcc >= 0) attrs.Add($"\"NORMAL\":{normAcc}");
                    if (uvAcc >= 0) attrs.Add($"\"TEXCOORD_0\":{uvAcc}");
                    if (jntAcc >= 0) attrs.Add($"\"JOINTS_0\":{jntAcc}");
                    if (wtAcc >= 0) attrs.Add($"\"WEIGHTS_0\":{wtAcc}");
                    int matIdx = (sub < smr.sharedMaterials.Length && smr.sharedMaterials[sub] != null &&
                                  matToIndex.TryGetValue(smr.sharedMaterials[sub], out int mi)) ? mi : 0;
                    prims.Add($"{{\"attributes\":{{{string.Join(",", attrs)}}},\"indices\":{idxAcc},\"material\":{matIdx}}}");
                }

                int meshIdx = meshesJson.Count;
                meshesJson.Add($"{{\"name\":\"{Escape(mesh.name)}\",\"primitives\":[{string.Join(",", prims)}]}}");
                if (nodeIndex.TryGetValue(smr.transform, out int nIdx))
                    meshNodeIndices.Add((nIdx << 16) | meshIdx);
            }

            stage = "nodes";
            // Build transform nodes
            var childrenOf = new List<int>[allTransforms.Length];
            for (int i = 0; i < allTransforms.Length; i++) childrenOf[i] = new List<int>();
            for (int i = 1; i < allTransforms.Length; i++)
            {
                if (allTransforms[i].parent != null && nodeIndex.TryGetValue(allTransforms[i].parent, out int pIdx))
                    childrenOf[pIdx].Add(i);
            }
            var meshForNode = new Dictionary<int, int>();
            foreach (int packed in meshNodeIndices) meshForNode[packed >> 16] = packed & 0xFFFF;

            for (int i = 0; i < allTransforms.Length; i++)
            {
                var t = allTransforms[i];
                var parts = new List<string> { $"\"name\":\"{Escape(t.name)}\"" };
                if (childrenOf[i].Count > 0) parts.Add($"\"children\":[{string.Join(",", childrenOf[i])}]");
                if (meshForNode.TryGetValue(i, out int mIdx))
                {
                    parts.Add($"\"mesh\":{mIdx}");
                    if (skinJoints.Count > 0) parts.Add("\"skin\":0");
                }
                Vector3 lp = t.localPosition; Quaternion lr = t.localRotation; Vector3 ls = t.localScale;
                parts.Add($"\"translation\":[{F(lp.x)},{F(lp.y)},{F(lp.z)}]");
                parts.Add($"\"rotation\":[{F(lr.x)},{F(lr.y)},{F(lr.z)},{F(lr.w)}]");
                parts.Add($"\"scale\":[{F(ls.x)},{F(ls.y)},{F(ls.z)}]");
                nodesJson.Add("{" + string.Join(",", parts) + "}");
            }

            string binFile = Sanitize(stem) + ".bin";
            File.WriteAllBytes(Path.Combine(outDir, binFile), bin.ToArray());

            var gltf = new StringBuilder();
            gltf.Append("{\n  \"asset\": {\"version\": \"2.0\", \"generator\": \"CGSSViewer\"},\n");
            gltf.Append($"  \"scene\": 0,\n  \"scenes\": [{{\"nodes\": [0]}}],\n");
            gltf.Append($"  \"nodes\": [{string.Join(",", nodesJson)}],\n");
            if (skinJoints.Count > 0)
                gltf.Append($"  \"skins\": [{{\"joints\": [{string.Join(",", skinJoints)}], \"inverseBindMatrices\": {ibmAccessor}}}],\n");
            gltf.Append($"  \"meshes\": [{string.Join(",", meshesJson)}],\n");
            if (materialsJson.Count > 0) gltf.Append($"  \"materials\": [{string.Join(",", materialsJson)}],\n");
            if (texturesJson.Count > 0) gltf.Append($"  \"textures\": [{string.Join(",", texturesJson)}],\n");
            if (imagesJson.Count > 0) gltf.Append($"  \"images\": [{string.Join(",", imagesJson)}],\n");
            gltf.Append($"  \"buffers\": [{{\"uri\": \"{Escape(binFile)}\", \"byteLength\": {bin.Length}}}],\n");
            gltf.Append($"  \"bufferViews\": [{string.Join(",", bufferViews)}],\n");
            gltf.Append($"  \"accessors\": [{string.Join(",", accessors)}]\n}}\n");

            outPath = Path.Combine(outDir, Sanitize(stem) + ".gltf");
            File.WriteAllText(outPath, gltf.ToString(), new UTF8Encoding(false));
            return true;
            }
            catch (Exception e)
            {
                error = $"[{stage}] {e.GetType().Name}: {e.Message}";
                Debug.LogError("[export] " + error);
                return false;
            }
        }

        public static bool ExportFbxAscii(GameObject root, string outDir, string stem, out string outPath, out string error)
        {
            outPath = null;
            error = null;
            if (root == null) { error = "no model loaded"; return false; }
            Directory.CreateDirectory(outDir);

            var renderers = root.GetComponentsInChildren<SkinnedMeshRenderer>(false);
            if (renderers.Length == 0) { error = "no SkinnedMeshRenderer on root"; return false; }

            var sb = new StringBuilder();
            sb.AppendLine("; FBX 7.4.0 project file");
            sb.AppendLine("FBXHeaderExtension:  {\n\tFBXHeaderVersion: 1003\n\tFBXVersion: 7400\n}");
            sb.AppendLine("Objects:  {");

            long id = 100000;
            var connections = new List<string>();
            foreach (var smr in renderers)
            {
                var mesh = smr.sharedMesh;
                if (mesh == null || mesh.vertexCount == 0) continue;
                long geoId = id++;
                long modelId = id++;
                var verts = mesh.vertices;
                sb.AppendLine($"\tGeometry: {geoId}, \"Geometry::{Escape(mesh.name)}\", \"Mesh\" {{");
                sb.Append($"\t\tVertices: *{verts.Length * 3} {{\n\t\t\ta: ");
                for (int i = 0; i < verts.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append($"{F(verts[i].x)},{F(verts[i].y)},{F(verts[i].z)}");
                }
                sb.AppendLine("\n\t\t}");
                var tris = mesh.triangles;
                sb.Append($"\t\tPolygonVertexIndex: *{tris.Length} {{\n\t\t\ta: ");
                for (int i = 0; i < tris.Length; i += 3)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append($"{tris[i]},{tris[i + 1]},{-tris[i + 2] - 1}");
                }
                sb.AppendLine("\n\t\t}");
                sb.AppendLine("\t}");
                sb.AppendLine($"\tModel: {modelId}, \"Model::{Escape(smr.name)}\", \"Mesh\" {{\n\t\tVersion: 232\n\t}}");
                connections.Add($"\tC: \"OO\",{geoId},{modelId}");
                connections.Add($"\tC: \"OO\",{modelId},0");
            }
            sb.AppendLine("}");
            sb.AppendLine("Connections:  {");
            foreach (var c in connections) sb.AppendLine(c);
            sb.AppendLine("}");

            outPath = Path.Combine(outDir, Sanitize(stem) + ".fbx");
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            return true;
        }

        static ushort MapBone(Transform[] bones, int localIdx, Dictionary<Transform, int> skinMap)
        {
            if (localIdx < 0 || localIdx >= bones.Length || bones[localIdx] == null) return 0;
            return skinMap.TryGetValue(bones[localIdx], out int idx) ? (ushort)idx : (ushort)0;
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
                ? $",\"min\":[{F(min.Value.x)},{F(min.Value.y)},{F(min.Value.z)}],\"max\":[{F(max.Value.x)},{F(max.Value.y)},{F(max.Value.z)}]"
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

        static string F(float v) => v.ToString("G6", CultureInfo.InvariantCulture);
        static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        static string Sanitize(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }
    }
}
