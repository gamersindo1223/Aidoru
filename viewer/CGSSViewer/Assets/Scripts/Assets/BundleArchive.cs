using System;
using System.Collections.Generic;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Read-only view of a plain UnityFS archive: the file table and the block
    /// data with every block decompressed.
    ///
    /// <see cref="BundlePlatform"/> already parses this layout to retarget a
    /// bundle, but it is verified and does its work inline; this class is the
    /// read side the texture decoder needs and deliberately shares nothing with
    /// it, so a change here cannot break the retarget.
    ///
    ///     "UnityFS\0" u32be version cstr unityVersion cstr unityRevision
    ///     i64be size u32be infoStored u32be infoRaw u32be flags
    ///     [ pad to 16 ] blocksInfo blockData...
    /// </summary>
    public sealed class BundleArchive
    {
        public struct Node
        {
            public string Path;
            public int Offset;
            public int Size;
        }

        public readonly List<Node> Nodes = new List<Node>();
        public byte[] Data;

        /// <summary>Parses <paramref name="plain"/>; null if it is not a UnityFS archive.</summary>
        public static BundleArchive TryRead(byte[] plain)
        {
            try
            {
                return Read(plain);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
            catch (IndexOutOfRangeException)
            {
                return null;
            }
        }

        static BundleArchive Read(byte[] d)
        {
            if (d == null || d.Length < 32) return null;
            if (d[0] != 'U' || d[1] != 'n' || d[2] != 'i' || d[3] != 't' ||
                d[4] != 'y' || d[5] != 'F' || d[6] != 'S') return null;

            int p = 8;
            uint version = ReadU32(d, ref p);
            SkipCString(d, ref p);                      // unityVersion
            SkipCString(d, ref p);                      // unityRevision
            ReadI64(d, ref p);                          // size
            uint infoStored = ReadU32(d, ref p);
            uint infoRaw = ReadU32(d, ref p);
            uint flags = ReadU32(d, ref p);

            if (version >= 7) p = (p + 15) & ~15;
            int infoStart = p;
            if (infoStart + (long)infoStored > d.Length) return null;

            byte[] info = Decode(d, infoStart, (int)infoStored, (int)infoRaw,
                                 (int)(flags & 0x3F));
            if (info == null || info.Length < 20) return null;

            int ip = 16;
            int blockCount = ReadI32(info, ref ip);
            if (blockCount < 0 || blockCount > 4096) return null;

            var raw = new int[blockCount];
            var stored = new int[blockCount];
            var blockFlags = new int[blockCount];
            for (int i = 0; i < blockCount; i++)
            {
                raw[i] = (int)ReadU32(info, ref ip);
                stored[i] = (int)ReadU32(info, ref ip);
                blockFlags[i] = ReadU16(info, ref ip);
            }

            int nodeCount = ReadI32(info, ref ip);
            if (nodeCount < 0 || nodeCount > 4096) return null;

            var archive = new BundleArchive();
            var offsets = new long[nodeCount];
            var sizes = new long[nodeCount];
            var paths = new string[nodeCount];
            for (int i = 0; i < nodeCount; i++)
            {
                offsets[i] = ReadI64(info, ref ip);
                sizes[i] = ReadI64(info, ref ip);
                ReadU32(info, ref ip);                  // node flags
                paths[i] = ReadCString(info, ref ip);
            }

            long total = 0;
            foreach (int r in raw) total += r;
            if (total > int.MaxValue) return null;

            archive.Data = new byte[total];
            int at = 0;
            int q = infoStart + (int)infoStored;
            for (int i = 0; i < blockCount; i++)
            {
                byte[] chunk = Decode(d, q, stored[i], raw[i], blockFlags[i] & 0x3F);
                if (chunk == null || chunk.Length != raw[i]) return null;
                Buffer.BlockCopy(chunk, 0, archive.Data, at, chunk.Length);
                at += chunk.Length;
                q += stored[i];
            }

            for (int i = 0; i < nodeCount; i++)
            {
                if (offsets[i] < 0 || sizes[i] < 0 ||
                    offsets[i] + sizes[i] > archive.Data.Length) return null;
                archive.Nodes.Add(new Node
                {
                    Path = paths[i],
                    Offset = (int)offsets[i],
                    Size = (int)sizes[i],
                });
            }
            return archive;
        }

        /// <summary>The node whose file name matches <paramref name="path"/>, or null.</summary>
        public Node? Find(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string name = FileNameOf(path);
            foreach (var node in Nodes)
                if (string.Equals(FileNameOf(node.Path), name, StringComparison.Ordinal))
                    return node;
            return null;
        }

        static string FileNameOf(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash >= 0 ? path.Substring(slash + 1) : path;
        }

        static byte[] Decode(byte[] src, int offset, int stored, int raw, int compression)
        {
            if (offset < 0 || stored < 0 || raw < 0 || offset + (long)stored > src.Length) return null;
            if (compression == 0)
            {
                var copy = new byte[stored];
                Buffer.BlockCopy(src, offset, copy, 0, stored);
                return copy;
            }
            if (compression != 2 && compression != 3) return null;   // LZ4 / LZ4HC
            try
            {
                return Lz4Block.Decompress(src, offset, stored, raw);
            }
            catch
            {
                return null;
            }
        }

        static uint ReadU32(byte[] d, ref int p)
        {
            if (p < 0 || p + 4 > d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            uint v = (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]);
            p += 4;
            return v;
        }

        static int ReadI32(byte[] d, ref int p)
        {
            if (p < 0 || p + 4 > d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            int v = d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3];
            p += 4;
            return v;
        }

        static int ReadU16(byte[] d, ref int p)
        {
            if (p < 0 || p + 2 > d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            int v = d[p] << 8 | d[p + 1];
            p += 2;
            return v;
        }

        static long ReadI64(byte[] d, ref int p)
        {
            long hi = ReadU32(d, ref p);
            long lo = ReadU32(d, ref p);
            return (hi << 32) | lo;
        }

        static void SkipCString(byte[] d, ref int p)
        {
            while (p < d.Length && d[p] != 0) p++;
            if (p >= d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            p++;
        }

        static string ReadCString(byte[] d, ref int p)
        {
            int start = p;
            SkipCString(d, ref p);
            var chars = new char[p - 1 - start];
            for (int i = 0; i < chars.Length; i++) chars[i] = (char)d[start + i];
            return new string(chars);
        }
    }
}
