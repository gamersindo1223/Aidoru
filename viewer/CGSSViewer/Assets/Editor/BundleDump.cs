using System;
using System.Collections.Generic;
using System.Linq;
using CGSSViewer.App;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Prints what a bundle holds, through the same loader the viewer uses.
    ///
    ///     -executeMethod CGSSViewer.EditorTools.BundleDump.Run
    ///
    /// It answers two questions the file format cannot: which assets Unity can
    /// actually instantiate, and where an accessory is meant to hang on the
    /// body. UnityPy cannot be used for this -- the bundles carry CGSS's own
    /// container and block-info layout, which only <see cref="BundleHost"/>
    /// unwraps.
    /// </summary>
    public static class BundleDump
    {
        static readonly string[] Targets =
        {
            "story_storydata_1000001.unity3d",
            "story_storydata_1000002.unity3d",
        };

        public static void Run()
        {
            try
            {
                var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                using (var host = new BundleHost(index))
                {
                    foreach (string name in Targets) Dump(host, name);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        /// <summary>
        /// Prints every transform of an assembled character whose name marks it
        /// as an attachment point, so an accessory knows where to hang.
        /// </summary>
        public static void Survey()
        {
            try
            {
                var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                var bodies = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string name in index.Names)
                {
                    if (!name.StartsWith("3d_md_body", StringComparison.Ordinal) ||
                        !name.EndsWith(".unity3d", StringComparison.Ordinal)) continue;
                    if (name.Contains("_flare") || name.Contains("_hq")) continue;
                    if (!index.TryGet(name, out var info) || !info.Present) continue;

                    const string prefix = "3d_md_body";
                    int end = name.IndexOf('_', prefix.Length);
                    if (end <= prefix.Length) continue;
                    string id = name.Substring(prefix.Length, end - prefix.Length);
                    if (!bodies.TryGetValue(id, out var best) || string.CompareOrdinal(name, best) < 0)
                        bodies[id] = name;
                }

                using (var host = new BundleHost(index))
                using (var builder = new CharacterBuilder(index, host, bodies))
                {
                    if (!builder.Build("3d_chara_head_0020_9001.unity3d"))
                    {
                        Debug.Log($"[dump] build failed: {builder.Error}");
                        return;
                    }

                    var all = builder.Root.GetComponentsInChildren<Transform>(true);
                    Debug.Log($"[dump] {all.Length} transforms");
                    foreach (var t in all)
                    {
                        if (t.name.IndexOf("attach", StringComparison.OrdinalIgnoreCase) < 0 &&
                            t.name.IndexOf("acc", StringComparison.OrdinalIgnoreCase) < 0 &&
                            t.name.IndexOf("hand", StringComparison.OrdinalIgnoreCase) < 0 &&
                            t.name.IndexOf("head", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        Debug.Log($"[dump]   {Path(t)}");
                    }

                    foreach (var renderer in builder.Root.GetComponentsInChildren<Renderer>(true))
                    {
                        var materials = renderer.sharedMaterials;
                        Debug.Log($"[dump]   renderer {Path(renderer.transform)} " +
                                  $"({string.Join(",", materials.Select(m => m != null ? m.name : "null"))})");
                    }

                    // Where the attachment bones sit in their parent's space:
                    // an accessory mesh is authored in that space, so its own
                    // bounds tell which bone it belongs on.
                    foreach (string name in new[] { "Head_Attach", "Head_Attach_L01", "Head_Attach_R01",
                                                    "Head_Height", "Hand_Attach_L", "Hand_Attach_R" })
                    {
                        var bone = all.FirstOrDefault(t => t.name == name);
                        if (bone == null) continue;
                        Debug.Log($"[dump]   bone {name} local={bone.localPosition} " +
                                  $"parent={bone.parent.name} world={bone.position}");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        static string Path(Transform t)
        {
            var parts = new List<string>();
            for (var at = t; at != null && parts.Count < 8; at = at.parent) parts.Add(at.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        static void Dump(BundleHost host, string name)
        {
            var bundle = host.Load(name);
            if (bundle == null)
            {
                Debug.Log($"[dump] {name}: will not load");
                return;
            }

            var assets = bundle.LoadAllAssets();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var asset in assets)
            {
                string type = asset.GetType().Name;
                counts.TryGetValue(type, out int n);
                counts[type] = n + 1;
            }

            Debug.Log($"[dump] {name}: {assets.Length} assets " +
                      string.Join(" ", counts.Select(kv => $"{kv.Key}={kv.Value}")));

            foreach (var clip in assets.OfType<AnimationClip>())
                Debug.Log($"[dump]   clip {clip.name} len={clip.length:F3}s " +
                          $"legacy={clip.legacy} loop={clip.isLooping}");

            foreach (var controller in assets.OfType<RuntimeAnimatorController>())
                Debug.Log($"[dump]   controller {controller.name} clips={controller.animationClips.Length}");

            foreach (var texture in assets.OfType<Texture2D>())
                Debug.Log($"[dump]   tex {texture.name} {texture.width}x{texture.height} {texture.format}");

            foreach (var asset in assets)
            {
                if (asset is Texture2D || asset is Mesh || asset is GameObject || asset is Material) continue;
                if (asset is TextAsset textAsset)
                {
                    string workDir = System.IO.Path.Combine(ViewerPaths.Root, "work");
                    System.IO.Directory.CreateDirectory(workDir);
                    string path = System.IO.Path.Combine(workDir, textAsset.name + ".bin");
                    System.IO.File.WriteAllBytes(path, textAsset.bytes);
                    Debug.Log($"[dump]   text {textAsset.name} {textAsset.bytes.Length} bytes -> {path}");
                    continue;
                }

                Debug.Log($"[dump]   asset {asset.GetType().Name} {asset.name}");
            }

            foreach (var mesh in assets.OfType<Mesh>())
            {
                var uv = mesh.uv;
                string uvRange = "";
                if (uv != null && uv.Length > 0)
                {
                    float minU = uv.Min(v => v.x), maxU = uv.Max(v => v.x);
                    float minV = uv.Min(v => v.y), maxV = uv.Max(v => v.y);
                    uvRange = $" uv=[{minU:F3}..{maxU:F3}, {minV:F3}..{maxV:F3}]";
                }
                Debug.Log($"[dump]   mesh {mesh.name} verts={mesh.vertexCount} sub={mesh.subMeshCount} " +
                          $"bounds={mesh.bounds.center}/{mesh.bounds.size}{uvRange}");
            }

            foreach (var material in assets.OfType<Material>())
            {
                var textureNames = material.GetTexturePropertyNames();
                var refs = textureNames
                    .Select(p => (p, t: material.GetTexture(p)))
                    .Where(x => x.t != null)
                    .Select(x => $"{x.p}={x.t.name}");
                Debug.Log($"[dump]   material {material.name} shader={(material.shader != null ? material.shader.name : "null")} " +
                          $"textures=[{string.Join(",", refs)}] color={material.GetColor("_Color")}");
            }

            foreach (var prefab in assets.OfType<GameObject>())
            {
                Debug.Log($"[dump]   prefab {prefab.name}");
                Walk(prefab.transform, 1);
                foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
                {
                    foreach (var material in renderer.sharedMaterials)
                    {
                        if (material == null) continue;
                        var properties = material.GetTexturePropertyNames();
                        var refs = properties
                            .Select(p => (p, t: material.GetTexture(p)))
                            .Where(x => x.t != null)
                            .Select(x => $"{x.p}={x.t.name}");
                        Debug.Log($"[dump]   mat {material.name} shader=" +
                                  $"{(material.shader != null ? material.shader.name : "null")} " +
                                  $"props=[{string.Join(",", properties)}] tex=[{string.Join(",", refs)}] " +
                                  $"color={material.GetColor("_Color")} " +
                                  $"mainTex={(material.mainTexture != null ? material.mainTexture.name : "null")}");
                    }
                }
            }

            var textures = host.Textures(name);
            Debug.Log($"[dump]   decoded {textures.Count} texture(s)");
        }

        static void Walk(Transform t, int depth)
        {
            if (depth > 6) return;
            string indent = new string(' ', depth * 2);
            var filter = t.GetComponent<MeshFilter>();
            string extra = "";
            if (filter != null && filter.sharedMesh != null)
            {
                var mesh = filter.sharedMesh;
                var renderer = t.GetComponent<MeshRenderer>();
                string materials = renderer != null
                    ? string.Join(",", renderer.sharedMaterials.Select(m => m != null ? m.name : "null"))
                    : "no renderer";
                extra = $" mesh={mesh.name}({mesh.vertexCount}v) colors={mesh.colors.Length} " +
                        $"materials=[{materials}]";
            }

            Debug.Log($"[dump] {indent}{t.name} pos={t.localPosition} rot={t.localEulerAngles} " +
                      $"scale={t.localScale}{extra}");
            for (int i = 0; i < t.childCount; i++) Walk(t.GetChild(i), depth + 1);
        }
    }
}
