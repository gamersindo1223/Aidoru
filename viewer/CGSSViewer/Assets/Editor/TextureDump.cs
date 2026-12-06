using System.IO;
using System.Linq;
using CGSSViewer.Assets;
using UnityEditor;
using UnityEngine;

namespace CGSSViewer.EditorTools
{
    /// <summary>
    /// Writes every texture of a bundle twice: once as the viewer decodes it,
    /// once as Unity decodes it. The pairs must match, and that is what proves
    /// the in-app decoder (ETC1 and RGB565) right across a whole bundle rather
    /// than on the one atlas it was developed against.
    ///
    ///     -executeMethod CGSSViewer.EditorTools.TextureDump.Run
    /// </summary>
    public static class TextureDump
    {
        static readonly string[] Bundles =
        {
            "3d_chara_head_0020_9001.unity3d",
            "3d_tx_body0020_0_0_0.unity3d",
        };

        public static void Run()
        {
            var index = BundleIndex.Load(ViewerPaths.Index, ViewerPaths.Cache);
            using (var host = new BundleHost(index))
            {
                foreach (string name in Bundles)
                {
                    try
                    {
                        Dump(host, index, name);
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogException(e);
                    }
                }
            }

            if (Application.isBatchMode) EditorApplication.Exit(0);
        }

        static void Dump(BundleHost host, BundleIndex index, string name)
        {
            string stem = Path.GetFileNameWithoutExtension(name);
            string dir = ViewerPaths.Root + "/viewer/preview/tex";

            foreach (var texture in host.Textures(name))
            {
                string path = $"{dir}/{stem}__{texture.name}__ours.png";
                TextureExport.Save(texture, path);
                Debug.Log($"[dump] ours {texture.name} {texture.width}x{texture.height} -> {path}");
            }

            // Unity's own decode of the same objects, for comparison.
            index.TryGet(name, out var info);
            byte[] plain = BundleHost.Unwrap(File.ReadAllBytes(index.PathOf(info)), name);
            var bundle = AssetBundle.LoadFromMemory(plain);
            if (bundle == null)
            {
                Debug.Log($"[dump] {name}: Unity refused the bundle");
                return;
            }

            foreach (var texture in bundle.LoadAllAssets().OfType<Texture2D>())
            {
                string path = $"{dir}/{stem}__{texture.name}__unity.png";
                TextureExport.Save(texture, path);
                Debug.Log($"[dump] unity {texture.name} {texture.width}x{texture.height} -> {path}");
            }
            bundle.Unload(true);
        }
    }
}
