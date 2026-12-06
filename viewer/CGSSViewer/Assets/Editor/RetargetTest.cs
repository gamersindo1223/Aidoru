using System.IO;
using System.Linq;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Separates "the retarget broke the streamed texture" from "this machine
    /// cannot decode the texture format": loads the same texture bundle twice,
    /// once through BundleHost (retargeted in memory) and once raw, and writes
    /// both to PNG.
    /// </summary>
    public static class RetargetTest
    {
        const string Name = "3d_tx_body0020_0_0_0.unity3d";

        public static void Run()
        {
            var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
            using (var host = new BundleHost(index))
            {
                var tex = host.Load(Name).LoadAllAssets().OfType<Texture2D>().FirstOrDefault();
                Report("retargeted", tex, ViewerPaths.Root + "/viewer/preview/rt_tex_retargeted.png");
            }

            index.TryGet(Name, out var info);
            byte[] raw = File.ReadAllBytes(index.PathOf(info));
            byte[] plain = BundleHost.Unwrap(raw, Name);
            var bundle = AssetBundle.LoadFromMemory(plain);
            var direct = bundle != null
                ? bundle.LoadAllAssets().OfType<Texture2D>().FirstOrDefault()
                : null;
            Report("original", direct, ViewerPaths.Root + "/viewer/preview/rt_tex_original.png");
            if (bundle != null) bundle.Unload(true);

            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        static void Report(string label, Texture2D tex, string path)
        {
            if (tex == null)
            {
                Debug.Log($"[rt] {label}: no texture");
                return;
            }

            Debug.Log($"[rt] {label}: {tex.name} {tex.width}x{tex.height} {tex.format} " +
                      $"mips={tex.mipmapCount} readable={tex.isReadable}");
            bool ok = TextureExport.Save(tex, path);
            Debug.Log($"[rt] {label}: save {ok} -> {path}");
        }
    }
}
