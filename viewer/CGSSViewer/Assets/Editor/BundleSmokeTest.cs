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
    /// Proves the whole asset path outside play mode: manifest -> hash -> file ->
    /// LZ4 -> AssetBundle -> objects. Run headless with
    ///
    ///   Unity.exe -batchmode -quit -projectPath &lt;repo&gt;/viewer/CGSSViewer \
    ///       -executeMethod CGSSViewer.EditorTools.BundleSmokeTest.Run -logFile -
    ///
    /// Expected sizes below were produced by the Python decoder
    /// (tools/decrypt.py) against the device's own copy of the same bundles, so a
    /// mismatch means the C# LZ4 decoder disagrees with a known-good one.
    /// </summary>
    public static class BundleSmokeTest
    {
        static readonly (string name, int expectedSize)[] Cases =
        {
            ("stamp_010501.unity3d", 29120),
            ("item_81020_s.unity3d", 20229),
            // Old (2017.4) and comic bundles: no known-good size, but they must load.
            ("comic_002_01_m.unity3d", -1),
            ("card_100001_sm.unity3d", -1),
        };

        [MenuItem("CGSS/Smoke Test Bundles")]
        public static void Run()
        {
            int failures = 0;
            try
            {
                var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
                Debug.Log($"[smoke] index: {index.Count:N0} bundles, root {index.Root}");

                foreach (var (name, expected) in Cases)
                {
                    if (!index.TryGet(name, out var info))
                    {
                        Debug.LogError($"[smoke] {name}: not in the index");
                        failures++;
                        continue;
                    }

                    string path = index.PathOf(info);
                    if (!File.Exists(path))
                    {
                        Debug.LogError($"[smoke] {name}: missing at {path}");
                        failures++;
                        continue;
                    }

                    byte[] raw = File.ReadAllBytes(path);
                    byte[] plain = BundleHost.Unwrap(raw, name);
                    bool sizeOk = expected < 0 || plain.Length == expected;
                    Debug.Log($"[smoke] {name}: {raw.Length:N0} on disk -> {plain.Length:N0} unwrapped " +
                              (expected < 0 ? "(no size check)" : $"(expected {expected:N0}: {(sizeOk ? "OK" : "MISMATCH")})"));
                    if (!sizeOk) failures++;

                    var bundle = AssetBundle.LoadFromMemory(plain);
                    if (bundle == null)
                    {
                        Debug.LogError($"[smoke] {name}: AssetBundle.LoadFromMemory returned null");
                        failures++;
                        continue;
                    }

                    string[] assets = bundle.GetAllAssetNames();
                    var types = bundle.LoadAllAssets()
                        .GroupBy(a => a.GetType().Name)
                        .OrderByDescending(g => g.Count())
                        .Select(g => $"{g.Key} x{g.Count()}");
                    Debug.Log($"[smoke] {name}: {assets.Length} assets [{string.Join(", ", types)}]");
                    foreach (string a in assets.Take(4)) Debug.Log($"[smoke]     {a}");
                    bundle.Unload(true);
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[smoke] aborted: {e}");
                failures++;
            }

            var summary = new StringBuilder($"[smoke] {failures} failure(s)");
            Debug.Log(summary.ToString());
            if (Application.isBatchMode) EditorApplication.Exit(failures == 0 ? 0 : 1);
        }
    }
}
