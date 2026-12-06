using System;
using System.Collections.Generic;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Minimal reader for the SerializedFile inside a UnityFS node: the header,
    /// the object table, and the <c>Texture2D</c> fields the texture decoder
    /// needs.
    ///
    /// Type trees are skipped rather than walked. Their blob is a fixed-size
    /// node array plus a string table, so it can be stepped over exactly, and
    /// the <c>Texture2D</c> layout below is then read positionally. Every field
    /// is validated before use, so an unexpected layout produces "no texture"
    /// rather than a crash or a garbage image.
    ///
    /// Endianness: the four header ints and the v22 extended block are
    /// big-endian, read before the endian flag that follows them; everything
    /// after that flag is in the file's own endianness, which is little-endian
    /// for these bundles.
    /// </summary>
    public sealed class SerializedFile
    {
        public const int ClassTexture2D = 28;

        public struct Object
        {
            public long PathId;
            public int Offset;      // absolute, inside this serialized file
            public int Size;
            public int TypeId;
        }

        public uint Version;
        public int DataOffset;
        public bool TypeTreeEnabled;
        public readonly List<int> TypeClassIds = new List<int>();
        public readonly List<Object> Objects = new List<Object>();

        /// <summary>Parses <paramref name="d"/>; null if it is not a serialized file.</summary>
        public static SerializedFile TryRead(byte[] d)
        {
            try
            {
                return Read(d);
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

        static SerializedFile Read(byte[] d)
        {
            if (d == null || d.Length < 20) return null;

            int p = 0;
            ReadU32Be(d, ref p);                          // metadata size
            ReadU32Be(d, ref p);                          // file size
            uint version = ReadU32Be(d, ref p);
            uint dataOffset = ReadU32Be(d, ref p);
            if (version < 9 || version > 32) return null;

            p += 1;                                       // endian flag: 0 = little
            p += 3;                                       // reserved
            if (version >= 22)
            {
                ReadU32Be(d, ref p);                      // metadata size
                ReadI64Be(d, ref p);                      // file size
                dataOffset = (uint)ReadI64Be(d, ref p);
                ReadI64Be(d, ref p);                      // unknown
            }

            var file = new SerializedFile { Version = version, DataOffset = (int)dataOffset };
            if (file.DataOffset < 0 || file.DataOffset > d.Length) return null;

            if (version >= 7) SkipCString(d, ref p);
            if (version >= 8) p += 4;                     // target platform
            if (version >= 13) file.TypeTreeEnabled = d[p++] != 0;

            int typeCount = ReadI32(d, ref p);
            if (typeCount < 0 || typeCount > 4096) return null;
            for (int i = 0; i < typeCount; i++)
            {
                int classId = ReadI32(d, ref p);
                file.TypeClassIds.Add(classId);

                if (version >= 16) p += 1;                // stripped
                if (version >= 17) p += 2;                // script type index
                if (version >= 13)
                {
                    if (classId == 114) p += 16;          // script id
                    p += 16;                              // old type hash
                }
                if (file.TypeTreeEnabled)
                {
                    int nodeCount = ReadI32(d, ref p);
                    int stringSize = ReadI32(d, ref p);
                    if (nodeCount < 0 || stringSize < 0) return null;
                    p += nodeCount * (version >= 19 ? 32 : 24);
                    p += stringSize;
                }
                if (version >= 21)
                {
                    int refTypes = ReadI32(d, ref p);
                    if (refTypes < 0 || refTypes > 4096) return null;
                    p += refTypes * 4;
                }
                if (p < 0 || p > d.Length) return null;
            }

            if (version >= 7 && version < 14) p += 4;     // big id enabled

            int objectCount = ReadI32(d, ref p);
            if (objectCount < 0 || objectCount > 1000000) return null;
            for (int i = 0; i < objectCount; i++)
            {
                p = (p + 3) & ~3;
                long pathId = ReadI64(d, ref p);
                long start = version >= 22 ? ReadI64(d, ref p) : ReadU32(d, ref p);
                uint size = ReadU32(d, ref p);
                int typeId = ReadI32(d, ref p);

                long absolute = file.DataOffset + start;
                if (absolute < 0 || absolute + size > d.Length) continue;
                file.Objects.Add(new Object
                {
                    PathId = pathId,
                    Offset = (int)absolute,
                    Size = (int)size,
                    TypeId = typeId,
                });
            }
            return file;
        }

        /// <summary>The class id a table type id refers to, or -1.</summary>
        public int ClassIdOf(int typeId)
        {
            if (typeId < 0 || typeId >= TypeClassIds.Count) return -1;
            return TypeClassIds[typeId];
        }

        /// <summary>Reads the fields of one <c>Texture2D</c> object.</summary>
        public static bool TryReadTexture(byte[] d, Object obj, uint version, out TextureInfo texture)
        {
            texture = default;
            int end = obj.Offset + obj.Size;
            int p = obj.Offset;
            if (p < 0 || end > d.Length || end - p < 8) return false;

            // m_Name
            int nameLength = ReadI32(d, ref p);
            if (nameLength < 0 || p + nameLength > end) return false;
            var chars = new char[nameLength];
            for (int i = 0; i < nameLength; i++)
            {
                char c = (char)d[p + i];
                if (c < 32 || c > 126) return false;
                chars[i] = c;
            }
            p = (p + nameLength + 3) & ~3;

            p += 4;                                       // forced fallback format
            p += 1;                                       // downscale fallback
            p += 1;                                       // alpha channel optional
            p = (p + 3) & ~3;

            if (p + 16 > end) return false;
            int width = ReadI32(d, ref p);
            int height = ReadI32(d, ref p);
            uint imageSize = ReadU32(d, ref p);

            // The older files that ship the 4-koma panels (version 17) have no
            // mips-stripped, streaming-priority or platform-blob fields.
            bool modern = version >= 20;
            if (modern) p += 4;                             // mips stripped
            int format = ReadI32(d, ref p);
            p += 4;                                         // mip count
            p += 4;                                         // 4 bools
            if (modern) p += 4;                             // streaming priority
            p += 4;                                         // image count
            p += 4;                                         // dimension
            p += 24;                                        // GL texture settings
            p += 4;                                         // lightmap format
            p += 4;                                         // color space

            if (modern)
            {
                int blobSize = ReadI32(d, ref p);
                if (blobSize < 0 || p + blobSize > end) return false;
                p += blobSize;
                p = (p + 3) & ~3;
            }

            int inlineSize = ReadI32(d, ref p);
            if (inlineSize < 0 || p + inlineSize > end) return false;
            int inlineOffset = p;
            p += inlineSize;
            p = (p + 3) & ~3;

            long streamOffset = 0;
            uint streamSize = 0;
            string streamPath = "";
            if (modern)
            {
                if (p + 16 > end) return false;
                streamOffset = ReadI64(d, ref p);
                streamSize = ReadU32(d, ref p);
                int pathLength = ReadI32(d, ref p);
                if (pathLength < 0 || pathLength > 1024 || p + pathLength > end) return false;
                var pathChars = new char[pathLength];
                for (int i = 0; i < pathLength; i++) pathChars[i] = (char)d[p + i];
                streamPath = new string(pathChars);
            }

            texture = new TextureInfo
            {
                Name = new string(chars),
                Width = width,
                Height = height,
                Format = format,
                ImageSize = imageSize,
                InlineOffset = inlineSize > 0 ? inlineOffset : -1,
                InlineSize = inlineSize,
                StreamPath = streamPath,
                StreamOffset = streamOffset,
                StreamSize = streamSize,
            };
            return true;
        }

        public struct TextureInfo
        {
            public string Name;
            public int Width;
            public int Height;
            public int Format;
            public uint ImageSize;
            public int InlineOffset;
            public int InlineSize;
            public string StreamPath;
            public long StreamOffset;
            public uint StreamSize;
        }

        static uint ReadU32Be(byte[] d, ref int p)
        {
            if (p < 0 || p + 4 > d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            uint v = (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]);
            p += 4;
            return v;
        }

        static long ReadI64Be(byte[] d, ref int p)
        {
            long hi = ReadU32Be(d, ref p);
            long lo = ReadU32Be(d, ref p);
            return (hi << 32) | lo;
        }

        static int ReadI32(byte[] d, ref int p)
        {
            if (p < 0 || p + 4 > d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            int v = d[p] | d[p + 1] << 8 | d[p + 2] << 16 | d[p + 3] << 24;
            p += 4;
            return v;
        }

        static uint ReadU32(byte[] d, ref int p)
        {
            return (uint)ReadI32(d, ref p);
        }

        static long ReadI64(byte[] d, ref int p)
        {
            uint lo = ReadU32(d, ref p);
            uint hi = ReadU32(d, ref p);
            return ((long)hi << 32) | lo;
        }

        static void SkipCString(byte[] d, ref int p)
        {
            while (p < d.Length && d[p] != 0) p++;
            if (p >= d.Length) throw new ArgumentOutOfRangeException(nameof(p));
            p++;
        }
    }
}
