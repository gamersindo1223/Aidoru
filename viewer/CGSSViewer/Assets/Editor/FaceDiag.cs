using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CGSSViewer.App;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Renders the head under the game's own expression clips.
    ///
    /// The clips are the mechanism (see <see cref="FaceSet"/>): each expression
    /// is one eyeL clip, one eyeR clip and one mouth clip played together. This
    /// walks them so the pictures can be compared against how the idol is meant
    /// to look, and so the mapping from expression name to clip triple is
    /// decided from evidence.
    ///
    ///     -executeMethod CGSSViewer.EditorTools.FaceDiag.Run
    /// </summary>
    public static class FaceDiag
    {
        const string Head = "3d_chara_head_0020_9001.unity3d";

        /// <summary>Expressions worth a picture, as clip triples.</summary>
        static readonly (string Name, string Left, string Right, string Mouth)[] Expressions =
        {
            ("normal", "face00_eyeL_open", "face00_eyeR_open", "face00_mouth_close"),
            ("smile", "face00_eyeL_closeSmile", "face00_eyeR_closeSmile", "face00_mouth_smile"),
            ("laugh", "face00_eyeL_openLaugh", "face00_eyeR_openLaugh", "face00_mouth_laugh"),
            ("wink", "face00_eyeL_open", "face00_eyeR_openWink", "face00_mouth_smile"),
            ("surprised", "face00_eyeL_openBig", "face00_eyeR_openBig", "face00_mouth_o"),
            ("sad", "face00_eyeL_halfDeep", "face00_eyeR_halfDeep", "face00_mouth_close"),
            ("shout", "face00_eyeL_open", "face00_eyeR_open", "face00_mouth_a"),
            ("blink", "face00_eyeL_close", "face00_eyeR_close", "face00_mouth_close"),
            ("face01", "face01_eyeL_close", "face01_eyeR_close", "face01_mouth_close"),
            ("face10", "face10_eyeL_open", "face10_eyeR_open", "face10_mouth_close"),
            ("face11_wink", "face11_eyeL_wink", "face11_eyeR_wink", "face11_mouth_close"),
        };

        public static void Run()
        {
            try
            {
                var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                var bodies = Bodies(index);
                using (var host = new BundleHost(index))
                using (var builder = new CharacterBuilder(index, host, bodies))
                {
                    if (!builder.Build(Head))
                    {
                        Debug.Log($"[face] build failed: {builder.Error}");
                        return;
                    }

                    var face = builder.Face;
                    if (face == null)
                    {
                        Debug.Log("[face] head has no expression clips");
                        return;
                    }

                    Debug.Log($"[face] {face.Count} clips; eyeL {face.Keys("eyeL").Count}, " +
                              $"eyeR {face.Keys("eyeR").Count}, mouth {face.Keys("mouth").Count}");
                    Debug.Log($"[face] eyeL: {string.Join(", ", face.Keys("eyeL"))}");

                    string dir = ViewerPaths.Root + "/viewer/preview/face";
                    Directory.CreateDirectory(dir);
                    foreach (var stale in Directory.GetFiles(dir, "*.png")) File.Delete(stale);

                    Shot(builder.Root, dir + "/00_rest.png");

                    // Which bones actually carry the head's vertices? If the
                    // face bones carry none, moving them cannot change a pixel
                    // and the face must be driven some other way.
                    Weights(builder.Root);
                    Control(builder.Root, dir);

                    foreach (var (name, left, right, mouth) in Expressions)
                    {
                        bool ok = face.Apply(left, right, mouth);
                        Debug.Log($"[face] {name}: {ok}");
                        Shot(builder.Root, $"{dir}/10_{name}.png");
                    }

                    // Each eye and mouth shape on its own, against a fixed
                    // counterpart, so the pictures show what a clip does.
                    foreach (string key in face.Keys("eyeL"))
                    {
                        face.Apply(key, "face00_eyeR_open", "face00_mouth_close");
                        Shot(builder.Root, $"{dir}/20_L_{key}.png");
                    }

                    foreach (string key in face.Keys("mouth"))
                    {
                        face.Apply("face00_eyeL_open", "face00_eyeR_open", key);
                        Shot(builder.Root, $"{dir}/30_M_{key}.png");
                    }

                    face.Apply("face00_eyeL_open", "face00_eyeR_open", "face00_mouth_close");
                    Debug.Log("[face] done");
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>Per-bone vertex counts, for the bones that matter.</summary>
        static void Weights(GameObject root)
        {
            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = renderer.sharedMesh;
                var bones = renderer.bones;
                if (mesh == null || bones == null || bones.Length == 0) continue;

                var weights = mesh.boneWeights;
                if (weights == null || weights.Length == 0)
                {
                    Debug.Log($"[face] {renderer.name}: no bone weights ({mesh.vertexCount} verts)");
                    continue;
                }

                var counts = new int[bones.Length];
                foreach (var w in weights)
                {
                    if (w.weight0 > 0.01f && w.boneIndex0 < counts.Length) counts[w.boneIndex0]++;
                    if (w.weight1 > 0.01f && w.boneIndex1 < counts.Length) counts[w.boneIndex1]++;
                    if (w.weight2 > 0.01f && w.boneIndex2 < counts.Length) counts[w.boneIndex2]++;
                    if (w.weight3 > 0.01f && w.boneIndex3 < counts.Length) counts[w.boneIndex3]++;
                }

                var named = new List<string>();
                for (int i = 0; i < bones.Length; i++)
                {
                    string name = bones[i] != null ? bones[i].name : "null";
                    if (name.StartsWith("Eye", StringComparison.Ordinal) ||
                        name.StartsWith("Mouth", StringComparison.Ordinal) ||
                        name.StartsWith("Eyebrow", StringComparison.Ordinal) ||
                        name == "Nose" || name == "Head" || name == "Neck")
                        named.Add($"{name}={counts[i]}");
                }

                int weighted = counts.Count(c => c > 0);
                Debug.Log($"[face] {renderer.name}: {weights.Length} verts, {weighted}/{bones.Length} bones weighted; " +
                          string.Join(" ", named));

                Where(mesh, bones, counts, weights);
            }
        }

        /// <summary>
        /// Where the vertices of a few bones sit, and which submesh draws them.
        /// Geometry that never shows up on screen is either buried inside the
        /// head or drawn by a submesh the rebuilt material does not show.
        /// </summary>
        static void Where(Mesh mesh, Transform[] bones, int[] counts, BoneWeight[] weights)
        {
            var vertices = mesh.vertices;
            var triangleSets = new List<HashSet<int>>();
            for (int s = 0; s < mesh.subMeshCount; s++)
                triangleSets.Add(new HashSet<int>(mesh.GetTriangles(s).Distinct()));

            foreach (string name in new[] { "Head", "Neck", "Eye_L", "Eye_up_01_L", "Eye_bottom_L", "Mouth_up_01_C", "Nose" })
            {
                int index = Array.FindIndex(bones, b => b != null && b.name == name);
                if (index < 0 || counts[index] == 0) continue;

                var bounds = new Bounds();
                bool first = true;
                var perSubmesh = new int[mesh.subMeshCount];
                for (int v = 0; v < vertices.Length && v < weights.Length; v++)
                {
                    var w = weights[v];
                    bool on = (w.boneIndex0 == index && w.weight0 > 0.01f) ||
                              (w.boneIndex1 == index && w.weight1 > 0.01f) ||
                              (w.boneIndex2 == index && w.weight2 > 0.01f) ||
                              (w.boneIndex3 == index && w.weight3 > 0.01f);
                    if (!on) continue;

                    if (first) { bounds = new Bounds(vertices[v], Vector3.zero); first = false; }
                    else bounds.Encapsulate(vertices[v]);

                    for (int s = 0; s < triangleSets.Count; s++)
                        if (triangleSets[s].Contains(v)) perSubmesh[s]++;
                }

                Debug.Log($"[face]   {name}: center {bounds.center} size {bounds.size} submesh verts [{string.Join(",", perSubmesh)}]");
            }
        }

        /// <summary>Shots that must change if the head is skinned at all.</summary>
        static void Control(GameObject root, string dir)
        {
            // Same pose, two distances: if these match, the render loop is
            // returning one stale frame and no face comparison means anything.
            Shot(root, dir + "/01_near.png", 0.30f);
            Shot(root, dir + "/02_far.png", 0.70f);

            var headMesh = root.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .FirstOrDefault(r => r.name == "M_Head");
            var head = headMesh != null ? headMesh.rootBone : null;
            if (head == null)
            {
                Debug.Log("[face] no head root bone for the control shot");
                return;
            }

            Quaternion rotation = head.localRotation;
            try
            {
                head.localRotation = rotation * Quaternion.Euler(0f, 0f, 25f);
                Shot(root, dir + "/03_head_tilt.png", 0.70f);
                Debug.Log($"[face] tilted {head.name}, {headMesh.bones.Length} bones");
            }
            finally
            {
                head.localRotation = rotation;
            }

            // A single eyelid bone, moved far enough that no framing can hide it.
            // The bone comes from the renderer's own array: the hierarchy can
            // hold a second transform of the same name that drives nothing.
            var lid = headMesh.bones.FirstOrDefault(b => b != null && b.name == "Eye_up_01_L");
            if (lid == null)
            {
                Debug.Log("[face] no eyelid bone in the renderer");
                return;
            }

            int duplicates = root.GetComponentsInChildren<Transform>(true)
                .Count(t => t.name == "Eye_up_01_L");
            Debug.Log($"[face] eyelid bones named Eye_up_01_L in the character: {duplicates}");

            Vector3 position = lid.localPosition;
            try
            {
                var before = Baked(headMesh);
                lid.localPosition = position + Vector3.down * 0.05f;
                var after = Baked(headMesh);

                float moved = 0f;
                int movedCount = 0;
                for (int i = 0; i < before.Length && i < after.Length; i++)
                {
                    float d = (before[i] - after[i]).magnitude;
                    if (d > 0.001f) movedCount++;
                    if (d > moved) moved = d;
                }
                Debug.Log($"[face] eyelid down: {movedCount} verts moved, max {moved:F4}");

                Shot(root, dir + "/04_eyelid_down.png", 0.30f);
                Shot(root, dir + "/05_eyelid_down_far.png", 0.70f);
            }
            finally
            {
                lid.localPosition = position;
            }
        }

        /// <summary>The skinned vertices as they stand now.</summary>
        static Vector3[] Baked(SkinnedMeshRenderer renderer)
        {
            var mesh = new Mesh();
            try
            {
                renderer.BakeMesh(mesh, true);
                return mesh.vertices;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        /// <summary>Idol id -> the body bundle the viewer pairs it with.</summary>
        static Dictionary<string, string> Bodies(BundleIndex index)
        {
            var bodies = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in index.Names)
            {
                if (!name.StartsWith("3d_md_body", StringComparison.Ordinal) ||
                    !name.EndsWith(".unity3d", StringComparison.Ordinal)) continue;
                if (name.Contains("_flare") || name.Contains("_hq")) continue;
                if (!index.TryGet(name, out var info) || !info.Present) continue;

                const string prefix = "3d_md_body";
                int start = prefix.Length;
                int end = name.IndexOf('_', start);
                if (end <= start) continue;
                string id = name.Substring(start, end - start);

                if (!bodies.TryGetValue(id, out var best) || string.CompareOrdinal(name, best) < 0)
                    bodies[id] = name;
            }
            return bodies;
        }

        static void Shot(GameObject root, string path, float distance = 0.52f)
        {
            // Frame the face: the eyes are the one pair of bones every head has,
            // and their midpoint is where the expression happens.
            var eyeBones = root.GetComponentsInChildren<Transform>(true)
                .Where(t => t.name == "Eye_L" || t.name == "Eye_R").ToArray();
            Vector3 pivot = eyeBones.Length == 2
                ? (eyeBones[0].position + eyeBones[1].position) * 0.5f
                : root.transform.position + Vector3.up * 1.4f;
            pivot += Vector3.down * 0.02f;

            var cameraObject = new GameObject("FaceDiagCamera");
            RenderTexture target = null;
            Texture2D read = null;
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(0.07f, 0.08f, 0.10f);
                camera.fieldOfView = 26f;
                camera.nearClipPlane = 0.02f;
                camera.farClipPlane = 200f;

                var rotation = Quaternion.Euler(4f, 180f, 0f);
                camera.transform.rotation = rotation;
                camera.transform.position = pivot + rotation * Vector3.back * distance;

                target = new RenderTexture(512, 512, 24);
                camera.targetTexture = target;
                camera.Render();

                read = new Texture2D(512, 512, TextureFormat.RGBA32, false);
                RenderTexture.active = target;
                read.ReadPixels(new Rect(0, 0, 512, 512), 0, 0);
                read.Apply();
                File.WriteAllBytes(path, read.EncodeToPNG());
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                if (read != null) UnityEngine.Object.DestroyImmediate(read);
                if (target != null)
                {
                    if (RenderTexture.active == target) RenderTexture.active = null;
                    target.Release();
                    UnityEngine.Object.DestroyImmediate(target);
                }
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }
    }
}
