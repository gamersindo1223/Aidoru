using System;
using System.IO;
using System.Linq;
using System.Text;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Dumps what is inside a handful of bundles, so the next viewer feature is
    /// written against their real contents instead of a guess.
    ///
    /// Names come from <c>&lt;root&gt;/viewer/probe.txt</c>, one per line, blank
    /// lines and <c>#</c> comments ignored.
    /// </summary>
    public static class BundleProbe
    {
        static readonly string[] Defaults =
        {
            "chara_002_00_base.unity3d",
            "chara_002_00_face_01.unity3d",
            "3d_live.unity3d",
            "live_atlas_liveui.unity3d",
        };

        [MenuItem("CGSS/Probe Bundles")]
        public static void Run()
        {
            string listPath = ViewerPaths.Root + "/viewer/probe.txt";
            string[] names = File.Exists(listPath)
                ? File.ReadAllLines(listPath)
                    .Select(line => line.Trim())
                    .Where(line => line.Length > 0 && !line.StartsWith("#"))
                    .ToArray()
                : Defaults;

            var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
            using var host = new BundleHost(index);

            foreach (string name in names)
            {
                try
                {
                    var bundle = host.Load(name);
                    var assets = bundle.LoadAllAssets();

                    var summary = new StringBuilder($"[probe] {name}: {assets.Length} assets");
                    foreach (var group in assets.GroupBy(a => a.GetType().Name)
                                 .OrderByDescending(g => g.Count()))
                        summary.Append($" {group.Key}x{group.Count()}");
                    Debug.Log(summary.ToString());

                    // Asset paths say what the bundle claims to hold even when
                    // LoadAllAssets comes back empty, which is how an empty
                    // body bundle gets told apart from a failed load.
                    string[] paths = bundle.GetAllAssetNames();
                    Debug.Log($"[probe]    paths({paths.Length}): {string.Join(", ", paths.Take(8))}" +
                              (bundle.isStreamedSceneAssetBundle ? "  [streamed scene]" : ""));

                    foreach (var asset in assets.OrderBy(a => a.GetType().Name).ThenBy(a => a.name))
                        Debug.Log($"[probe]    {asset.GetType().Name}  {asset.name}  {Detail(asset)}");

                    host.Unload(name);
                }
                catch (Exception e)
                {
                    Debug.LogError($"[probe] {name}: {e.Message}");
                }
            }
        }

        static string Detail(UnityEngine.Object asset) => asset switch
        {
            Mesh mesh => $"{mesh.vertexCount} verts, {mesh.subMeshCount} submeshes",
            Texture2D tex => $"{tex.width}x{tex.height} {tex.format}",
            Material mat => $"shader={(mat.shader != null ? mat.shader.name : "null")}",
            AnimationClip clip => $"{clip.length:F2}s",
            AudioClip clip => $"{clip.length:F2}s {clip.frequency}Hz",
            TextAsset text => $"{text.text.Length} chars: {Head(text.text, 400)}",
            GameObject go => Components(go),
            _ => "",
        };

        /// <summary>First <paramref name="max"/> characters, newlines flattened.</summary>
        static string Head(string text, int max)
        {
            string flat = text.Replace('\r', ' ').Replace('\n', ' ');
            return flat.Length <= max ? flat : flat.Substring(0, max) + " ...";
        }

        static string Components(GameObject go)
        {
            var parts = go.GetComponentsInChildren<Component>(true)
                .Where(c => c != null)
                .GroupBy(c => c.GetType().Name)
                .Select(g => $"{g.Key}x{g.Count()}");
            return string.Join(", ", parts);
        }
    }
}
