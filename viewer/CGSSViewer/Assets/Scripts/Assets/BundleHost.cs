using System;
using System.Collections.Generic;
using System.IO;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Opens CGSS asset bundles straight from the downloaded cache.
    ///
    /// Files on disk are not plain bundles. Each is
    ///
    ///     u32 magic = 100, u32 rawSize, u32 compressedSize, u32 method = 1
    ///     [ LZ4 block, compressedSize bytes ]
    ///
    /// and the block expands to an ordinary UnityFS bundle. The device's own copy
    /// was compared byte for byte against the decompressed CDN file and matches
    /// exactly, so this is the game's only container format -- there is no key.
    /// Decompressing in memory avoids writing ~3x the cache size to disk.
    /// </summary>
    public sealed class BundleHost : IDisposable
    {
        const uint ContainerMagic = CgssFormat.Lz4ContainerMagic;
        const int HeaderSize = CgssFormat.Lz4ContainerHeaderSize;
        const uint MethodLz4Raw = CgssFormat.Lz4ContainerMethodRaw;

        readonly BundleIndex _index;
        readonly Dictionary<string, AssetBundle> _open = new(StringComparer.Ordinal);
        readonly Dictionary<string, List<Texture2D>> _textures = new(StringComparer.Ordinal);

        public BundleHost(BundleIndex index)
        {
            _index = index ?? throw new ArgumentNullException(nameof(index));
        }

        public int LoadedCount => _open.Count;

        /// <summary>
        /// Reads a cached file without treating it as a Unity bundle. Audio
        /// banks (`*.acb`) live in the same content-addressed cache but are CRI
        /// containers, so they go through the ACB decoder instead.
        /// </summary>
        public byte[] ReadRaw(string name)
        {
            if (!_index.TryGet(name, out var info))
                throw new FileNotFoundException($"'{name}' is not in the asset manifest");
            if (!info.Present)
                throw new FileNotFoundException($"'{name}' is in the manifest but was never downloaded");
            return File.ReadAllBytes(_index.PathOf(info));
        }

        public bool Has(string name) => _index.TryGet(name, out var info) && info.Present;

        public AssetBundle Load(string name)
        {
            if (_open.TryGetValue(name, out var already)) return already;

            if (!_index.TryGet(name, out var info))
                throw new FileNotFoundException($"'{name}' is not in the asset manifest");
            if (!info.Present)
                throw new FileNotFoundException($"'{name}' is in the manifest but was never downloaded");

            string path = _index.PathOf(info);
            byte[] plain = Unwrap(File.ReadAllBytes(path), name);

            // The cache is Android. A player refuses an Android bundle, so the
            // serialized files are retargeted to this platform in memory: the
            // viewer has no offline conversion step, the downloaded assets work
            // as they are.
            byte[] loadable = BundlePlatform.Retarget(plain, BundlePlatform.Windows64);
            if (loadable == null)
            {
                loadable = plain;
                Debug.LogWarning($"[assets] {name}: not a UnityFS archive this build understands; " +
                                 "loading it unchanged (works in the Editor only)");
            }

            var bundle = AssetBundle.LoadFromMemory(loadable);
            if (bundle == null)
                throw new InvalidDataException($"'{name}': Unity refused the bundle at {path}");

            _open[name] = bundle;
            return bundle;
        }

        /// <summary>
        /// The bundle's textures, decoded here rather than by Unity.
        ///
        /// Every idol texture is ETC1 or RGB565, and a player build refuses to
        /// decode ETC at all ("ETC1 compressed textures are not supported when
        /// publishing to Standalone"), so the assets Unity hands back are blank.
        /// The image bytes are therefore read out of the archive and decoded by
        /// <see cref="BundleTextures"/>. The result is cached per bundle and
        /// destroyed with it.
        /// </summary>
        public IReadOnlyList<Texture2D> Textures(string name)
        {
            if (_textures.TryGetValue(name, out var cached)) return cached;

            var decoded = new List<Texture2D>();
            if (_index.TryGet(name, out var info) && info.Present)
            {
                byte[] plain = Unwrap(File.ReadAllBytes(_index.PathOf(info)), name);
                decoded = BundleTextures.Decode(plain, name);
                Debug.Log($"[tex] {name}: {decoded.Count} texture(s) decoded");
            }
            else
            {
                Debug.Log($"[tex] {name}: not downloaded, no textures");
            }

            _textures[name] = decoded;
            return decoded;
        }

        /// <summary>Releases one bundle and everything it loaded.</summary>
        public void Unload(string name)
        {
            DestroyTextures(name);
            if (!_open.TryGetValue(name, out var bundle)) return;
            _open.Remove(name);
            if (bundle != null) bundle.Unload(true);
        }

        /// <summary>Releases every open bundle -- used when switching character.</summary>
        public void UnloadAll()
        {
            foreach (var bundle in _open.Values)
                if (bundle != null) bundle.Unload(true);
            _open.Clear();

            // DestroyTextures removes from _textures, so walk a copy of the keys.
            foreach (var name in new List<string>(_textures.Keys)) DestroyTextures(name);
            _textures.Clear();
        }

        void DestroyTextures(string name)
        {
            if (!_textures.TryGetValue(name, out var list)) return;
            foreach (var texture in list)
                if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            _textures.Remove(name);
        }

        /// <summary>Strips the CGSS container, returning a plain UnityFS image.</summary>
        public static byte[] Unwrap(byte[] raw, string nameForErrors = null)
        {
            if (raw.Length >= HeaderSize)
            {
                uint magic = BitConverter.ToUInt32(raw, 0);
                uint rawSize = BitConverter.ToUInt32(raw, 4);
                uint compressed = BitConverter.ToUInt32(raw, 8);
                uint method = BitConverter.ToUInt32(raw, 12);
                if (magic == ContainerMagic && method == MethodLz4Raw && HeaderSize + (long)compressed <= raw.Length)
                {
                    try
                    {
                        return Lz4Block.Decompress(raw, HeaderSize, (int)compressed, (int)rawSize);
                    }
                    catch (Exception e)
                    {
                        throw new InvalidDataException($"{nameForErrors ?? "bundle"}: container did not decompress: {e.Message}", e);
                    }
                }
            }

            // Already plain (the form the game keeps on device), or something else
            // Unity will reject with a clearer message than we could invent.
            return raw;
        }

        public void Dispose()
        {
            UnloadAll();
        }
    }
}
