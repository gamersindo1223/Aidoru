using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CGSSViewer.Generated;

namespace CGSSViewer.Assets
{
    public sealed class BundleInfo
    {
        public string Name;
        public string Hash;
        public long Size;
        public bool Present;
    }

    /// <summary>
    /// The game's asset manifest, flattened to name -> content hash by
    /// <c>tools/build_bundle_index.py</c>.
    ///
    /// The cache is content-addressed: a bundle is only findable from its hash,
    /// so every load is name -> hash -> &lt;root&gt;/&lt;hash[0:2]&gt;/&lt;hash&gt;.
    /// </summary>
    public sealed class BundleIndex
    {
        readonly Dictionary<string, BundleInfo> _byName;

        public string Root { get; }
        public int Count => _byName.Count;
        public IEnumerable<string> Names => _byName.Keys;

        BundleIndex(Dictionary<string, BundleInfo> byName, string root)
        {
            _byName = byName;
            Root = root;
        }

        public bool TryGet(string name, out BundleInfo info) => _byName.TryGetValue(name, out info);

        public string PathOf(BundleInfo info)
        {
            if (string.IsNullOrEmpty(info.Hash) || info.Hash.Length < 2)
                throw new InvalidOperationException($"{info.Name}: no content hash");
            return Path.Combine(Root, info.Hash.Substring(0, 2), info.Hash);
        }

        public static BundleIndex Load(string binPath, string root)
        {
            using var fs = new FileStream(binPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
            using var r = new BinaryReader(fs, Encoding.UTF8);

            string magic = Encoding.ASCII.GetString(r.ReadBytes(4));
            if (magic != CgssFormat.BundleIndexMagic)
                throw new InvalidDataException($"{binPath}:0x0: expected magic '{CgssFormat.BundleIndexMagic}', got '{magic}'");
            ushort version = r.ReadUInt16();
            if (version != CgssFormat.BundleIndexVersion)
                throw new InvalidDataException($"{binPath}:0x4: index version {version}, expected {CgssFormat.BundleIndexVersion}");

            int count = checked((int)r.ReadUInt32());
            var map = new Dictionary<string, BundleInfo>(count, StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                int nameLen = r.ReadUInt16();
                string name = Encoding.UTF8.GetString(r.ReadBytes(nameLen));
                int hashLen = r.ReadUInt16();
                string hash = Encoding.ASCII.GetString(r.ReadBytes(hashLen));
                long size = checked((long)r.ReadUInt64());
                bool present = r.ReadByte() != 0;
                map[name] = new BundleInfo { Name = name, Hash = hash, Size = size, Present = present };
            }
            return new BundleIndex(map, root);
        }
    }
}
