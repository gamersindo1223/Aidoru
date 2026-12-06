using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Turns the <c>Texture2D</c> objects of a bundle into real textures.
    ///
    /// Unity's own copies come back white in a player build (ETC is refused on
    /// Standalone), so the image bytes are pulled out of the archive by hand and
    /// decoded: the SerializedFile says which <c>.resS</c> range a texture uses,
    /// and <see cref="TextureDecoder"/> turns that into RGBA32.
    /// </summary>
    public static class BundleTextures
    {
        /// <summary>
        /// Every decodable texture in <paramref name="plain"/>. Never returns
        /// null; textures that cannot be decoded are logged and skipped.
        /// </summary>
        public static List<Texture2D> Decode(byte[] plain, string label = null)
        {
            var textures = new List<Texture2D>();
            var archive = BundleArchive.TryRead(plain);
            if (archive == null) return textures;

            foreach (var node in archive.Nodes)
            {
                if (node.Path.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    node.Path.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                    continue;

                var fileBytes = new byte[node.Size];
                Buffer.BlockCopy(archive.Data, node.Offset, fileBytes, 0, node.Size);

                var file = SerializedFile.TryRead(fileBytes);
                if (file == null) continue;

                foreach (var obj in file.Objects)
                {
                    if (file.ClassIdOf(obj.TypeId) != SerializedFile.ClassTexture2D) continue;
                    if (!SerializedFile.TryReadTexture(fileBytes, obj, file.Version, out var info)) continue;

                    var texture = Build(archive, fileBytes, info, label);
                    if (texture != null) textures.Add(texture);
                }
            }
            return textures;
        }

        static Texture2D Build(BundleArchive archive, byte[] fileBytes,
                               SerializedFile.TextureInfo info, string label)
        {
            if (info.Width <= 0 || info.Height <= 0 ||
                info.Width > 8192 || info.Height > 8192)
                return null;

            int bits = TextureDecoder.BitsPerPixel(info.Format);

            Debug.Log($"[tex] {info.Name}: {info.Width}x{info.Height} format={info.Format} " +
                      $"imageSize={info.ImageSize} inline={info.InlineSize} " +
                      $"stream={info.StreamSize} path='{info.StreamPath}'");

            if (bits == 0)
            {
                return null;
            }

            long expected = (long)((info.Width * (long)info.Height * bits + 7) / 8);
            byte[] source;
            int offset;

            if (info.StreamSize > 0)
            {
                var node = archive.Find(info.StreamPath);
                if (node == null)
                {
                    Debug.Log($"[tex] {info.Name}: no node for '{info.StreamPath}'");
                    return null;
                }
                var value = node.Value;
                long start = value.Offset + info.StreamOffset;
                long available = Math.Min(value.Size - info.StreamOffset, info.StreamSize);
                if (start < 0 || available < expected)
                {
                    Debug.Log($"[tex] {info.Name}: stream range {info.StreamOffset}+{info.StreamSize} " +
                              $"of {value.Size} does not hold {expected} bytes");
                    return null;
                }
                source = archive.Data;
                offset = (int)start;
            }
            else if (info.InlineSize > 0)
            {
                if (info.InlineSize < expected) return null;
                source = fileBytes;
                offset = info.InlineOffset;
            }
            else
            {
                return null;
            }

            var pixels = TextureDecoder.Decode(source, offset, info.Width, info.Height, info.Format);
            if (pixels == null) return null;

            var texture = new Texture2D(info.Width, info.Height, TextureFormat.RGBA32, false)
            {
                name = info.Name,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            return texture;
        }
    }
}
