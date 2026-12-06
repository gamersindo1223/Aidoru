using System;
using System.IO;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Writes a texture to disk as a PNG.
    ///
    /// Textures that come out of a bundle are not marked readable, so
    /// <c>EncodeToPNG</c> refuses them outright; the only way through is a
    /// RenderTexture blit and a read-back, which works for any source.
    /// </summary>
    public static class TextureExport
    {
        public static bool Save(Texture source, string path)
        {
            if (source == null) return false;

            RenderTexture previous = RenderTexture.active;
            RenderTexture rt = null;
            Texture2D copy = null;
            try
            {
                int width = Mathf.Max(1, source.width);
                int height = Mathf.Max(1, source.height);

                rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);

                // Bind the destination before blitting. When the source is a
                // RenderTexture that is still the active target (a camera's own
                // target, typically), leaving it bound makes the blit read from
                // the surface it is writing to and the result comes back white.
                RenderTexture.active = rt;
                Graphics.Blit(source, rt);

                copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                copy.Apply();

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, copy.EncodeToPNG());
                return true;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
            finally
            {
                RenderTexture.active = previous;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                if (copy != null) UnityEngine.Object.DestroyImmediate(copy);
            }
        }
    }
}
