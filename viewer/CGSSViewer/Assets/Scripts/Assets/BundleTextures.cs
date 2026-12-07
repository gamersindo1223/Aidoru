using System;
using System.Collections.Generic;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Turns the <c>Texture2D</c> objects of a bundle into decoded RGBA32 textures,
    /// using the SerializedFile's embedded TypeTree and preserving mipmaps when present.
    /// </summary>
    public static class BundleTextures
    {
        public static List<Texture2D> Decode(byte[] plain, string label = null)
        {
            var textures = new List<Texture2D>();
            var archive = BundleArchive.TryRead(plain);
            if (archive == null)
            {
                Debug.LogWarning($"[tex] {label ?? "bundle"}: archive parse failed");
                return textures;
            }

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
                    if (!file.TryReadTexture(fileBytes, obj, out var info)) continue;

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

            long expected = TextureDecoder.LevelZeroByteSize(info.Width, info.Height, info.Format);
            Debug.Log($"[tex] {info.Name}: {info.Width}x{info.Height} format={info.Format} mips={info.MipCount} " +
                      $"imageSize={info.ImageSize} inline={info.InlineSize} " +
                      $"stream={info.StreamSize} path='{info.StreamPath}'");

            if (expected <= 0)
            {
                Debug.LogWarning($"[tex] {label ?? info.Name}: unsupported TextureFormat {info.Format}");
                return null;
            }

            byte[] source;
            int offset;

            if (info.StreamSize > 0)
            {
                var node = archive.Find(info.StreamPath);
                if (node == null)
                {
                    Debug.LogWarning($"[tex] {info.Name}: missing stream node '{info.StreamPath}'");
                    return null;
                }
                var value = node.Value;
                long start = value.Offset + info.StreamOffset;
                long available = Math.Min(value.Size - info.StreamOffset, info.StreamSize);
                if (start < 0 || available < expected)
                {
                    Debug.LogWarning($"[tex] {info.Name}: stream range {info.StreamOffset}+{info.StreamSize} " +
                                     $"of {value.Size} smaller than mip0 {expected} bytes");
                    return null;
                }
                source = archive.Data;
                offset = (int)start;
            }
            else if (info.InlineSize > 0)
            {
                if (info.InlineSize < expected)
                {
                    Debug.LogWarning($"[tex] {info.Name}: inline size {info.InlineSize} < mip0 {expected}");
                    return null;
                }
                source = fileBytes;
                offset = info.InlineOffset;
            }
            else
            {
                return null;
            }

            var pixels = TextureDecoder.Decode(source, offset, info.Width, info.Height, info.Format);
            if (pixels == null) return null;

            bool useMipChain = info.MipCount > 1;
            var texture = new Texture2D(info.Width, info.Height, TextureFormat.RGBA32, useMipChain)
            {
                name = info.Name,
                wrapModeU = ToWrapMode(info.WrapU),
                wrapModeV = ToWrapMode(info.WrapV),
            };
            texture.SetPixels32(pixels);
            texture.Apply(useMipChain, false);
            return texture;
        }

        static TextureWrapMode ToWrapMode(int mode)
        {
            switch (mode)
            {
                case 1: return TextureWrapMode.Clamp;
                case 2: return TextureWrapMode.Mirror;
                case 3: return TextureWrapMode.MirrorOnce;
                default: return TextureWrapMode.Repeat;
            }
        }
    }
}
