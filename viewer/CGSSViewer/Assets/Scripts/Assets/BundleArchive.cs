using System;
using System.Collections.Generic;
using CGSSViewer.Generated;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Read-only view of a plain UnityFS archive (v6, v7, v8): the file table
    /// and the decompressed block stream, supporting both front and end-placed
    /// <c>blocksInfo</c> (<c>0x80</c>) and v8 16-byte block alignment (<c>0x200</c>).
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
        public uint Version;
        public string UnityRevision;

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
            string sig = CgssFormat.UnityFsSignature;
            for (int i = 0; i < sig.Length; i++)
                if (d[i] != sig[i]) return null;
            if (d[sig.Length] != 0) return null;

            int p = sig.Length + 1;
            uint version = ReadU32(d, ref p);
            SkipCString(d, ref p);                      // unityVersion ("5.x.x")
            string unityRev = ReadCString(d, ref p);    // unityRevision ("2022.3.40f1")
            long fileSize = ReadI64(d, ref p);
            uint infoStored = ReadU32(d, ref p);
            uint infoRaw = ReadU32(d, ref p);
            uint flags = ReadU32(d, ref p);

            if (version >= 7) p = (p + 15) & ~15;
            if (infoStored > int.MaxValue || infoRaw > int.MaxValue) return null;

            int infoStart;
            int dataStart;
            if ((flags & CgssFormat.ArchiveBlocksAtEndFlag) != 0)
            {
                long endBase = fileSize > 0 && fileSize <= d.Length ? fileSize : d.Length;
                infoStart = (int)(endBase - infoStored);
                dataStart = p;
                if ((flags & CgssFormat.ArchiveBlockAlignFlag) != 0)
                    dataStart = (dataStart + 15) & ~15;
            }
            else
            {
                infoStart = p;
                dataStart = infoStart + (int)infoStored;
                if ((flags & CgssFormat.ArchiveBlockAlignFlag) != 0)
                    dataStart = (dataStart + 15) & ~15;
            }

            if (infoStart < 0 || infoStart + (long)infoStored > d.Length) return null;

            byte[] info = Decode(d, infoStart, (int)infoStored, (int)infoRaw,
                                 (int)(flags & 0x3F));
            if (info == null || info.Length < 20) return null;

            int ip = 16;
            int blockCount = ReadI32(info, ref ip);
            if (blockCount < 0 || blockCount > 16384) return null;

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
            if (nodeCount < 0 || nodeCount > 16384) return null;

            var archive = new BundleArchive { Version = version, UnityRevision = unityRev };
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
            int q = dataStart;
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

        static ushort ReadU16(byte[] d, ref int p)
        {
            if (p + 2 > d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            ushort v = (ushort)(d[p] << 8 | d[p + 1]);
            p += 2;
            return v;
        }

        static uint ReadU32(byte[] d, ref int p)
        {
            if (p + 4 > d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            uint v = (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]);
            p += 4;
            return v;
        }

        static int ReadI32(byte[] d, ref int p) => (int)ReadU32(d, ref p);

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
            int len = p - 1 - start;
            var chars = new char[len];
            for (int i = 0; i < len; i++) chars[i] = (char)d[start + i];
            return new string(chars);
        }
    }
}
