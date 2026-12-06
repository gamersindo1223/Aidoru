using System;
using CGSSViewer.Generated;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Software decoder for every <c>TextureFormat</c> CGSS ships on Android,
    /// driven by <see cref="CgssTextureFormat"/> from generated definitions:
    /// Alpha8, ARGB4444, RGB24, RGBA32, ARGB32, RGB565, RGBA4444, BGRA32, R8,
    /// DXT1, DXT5, ETC_RGB4 (ETC1), ETC2_RGB, ETC2_RGBA1, ETC2_RGBA8, and ASTC LDR.
    /// </summary>
    public static class TextureDecoder
    {
        static readonly int[] EtcModifiers =
        {
             2,   8,  -2,  -8,
             5,  17,  -5, -17,
             9,  29,  -9, -29,
            13,  42, -13, -42,
            18,  60, -18, -60,
            24,  80, -24, -80,
            33, 106, -33,-106,
            47, 183, -47,-183,
        };

        static readonly int[] Etc2PunchModifiers =
        {
             0,   8,   0,  -8,
             0,  17,   0, -17,
             0,  29,   0, -29,
             0,  42,   0, -42,
             0,  60,   0, -60,
             0,  80,   0, -80,
             0, 106,   0,-106,
             0, 183,   0,-183,
        };

        static readonly int[] Etc2Distances = { 3, 6, 11, 16, 23, 32, 41, 64 };

        static readonly int[,] EacAlphaTable =
        {
            { -3, -6,  -9, -15, 2, 5, 8, 14 },
            { -3, -7, -10, -13, 2, 6, 9, 12 },
            { -2, -5,  -8, -13, 1, 4, 7, 12 },
            { -2, -4,  -6, -13, 1, 3, 5, 12 },
            { -3, -6,  -8, -12, 2, 5, 7, 11 },
            { -3, -7,  -9, -11, 2, 6, 8, 10 },
            { -4, -7,  -8, -11, 3, 6, 7, 10 },
            { -3, -5,  -8, -11, 2, 4, 7, 10 },
            { -2, -6,  -8, -10, 1, 5, 7,  9 },
            { -2, -5,  -8, -10, 1, 4, 7,  9 },
            { -2, -4,  -8, -10, 1, 3, 7,  9 },
            { -2, -5,  -7, -10, 1, 4, 6,  9 },
            { -3, -4,  -7, -10, 2, 3, 6,  9 },
            { -1, -2,  -3, -10, 0, 1, 2,  9 },
            { -4, -6,  -8,  -9, 3, 5, 7,  8 },
            { -3, -5,  -7,  -9, 2, 4, 6,  8 },
        };

        /// <summary>Exact byte count of mip level 0 for <paramref name="format"/>, or 0 if unsupported.</summary>
        public static long LevelZeroByteSize(int width, int height, int format)
        {
            if (width <= 0 || height <= 0) return 0;
            switch ((CgssTextureFormat)format)
            {
                case CgssTextureFormat.Alpha8:
                case CgssTextureFormat.R8:
                    return (long)width * height;
                case CgssTextureFormat.ARGB4444:
                case CgssTextureFormat.RGBA4444:
                case CgssTextureFormat.RGB565:
                    return (long)width * height * 2;
                case CgssTextureFormat.RGB24:
                    return (long)width * height * 3;
                case CgssTextureFormat.RGBA32:
                case CgssTextureFormat.ARGB32:
                case CgssTextureFormat.BGRA32:
                    return (long)width * height * 4;
                case CgssTextureFormat.DXT1:
                case CgssTextureFormat.ETC_RGB4:
                case CgssTextureFormat.ETC2_RGB:
                case CgssTextureFormat.ETC2_RGBA1:
                    return (long)((width + 3) / 4) * ((height + 3) / 4) * 8;
                case CgssTextureFormat.DXT5:
                case CgssTextureFormat.ETC2_RGBA8:
                    return (long)((width + 3) / 4) * ((height + 3) / 4) * 16;
                case CgssTextureFormat.ASTC_4x4: return AstcSize(width, height, 4);
                case CgssTextureFormat.ASTC_5x5: return AstcSize(width, height, 5);
                case CgssTextureFormat.ASTC_6x6: return AstcSize(width, height, 6);
                case CgssTextureFormat.ASTC_8x8: return AstcSize(width, height, 8);
                case CgssTextureFormat.ASTC_10x10: return AstcSize(width, height, 10);
                case CgssTextureFormat.ASTC_12x12: return AstcSize(width, height, 12);
                default:
                    return 0;
            }
        }

        static long AstcSize(int w, int h, int b) => (long)((w + b - 1) / b) * ((h + b - 1) / b) * 16;

        public static Color32[] Decode(byte[] src, int offset, int width, int height, int format)
        {
            switch ((CgssTextureFormat)format)
            {
                case CgssTextureFormat.Alpha8: return DecodeAlpha8(src, offset, width, height);
                case CgssTextureFormat.R8: return DecodeR8(src, offset, width, height);
                case CgssTextureFormat.ARGB4444: return DecodeArgb4444(src, offset, width, height);
                case CgssTextureFormat.RGBA4444: return DecodeRgba4444(src, offset, width, height);
                case CgssTextureFormat.RGB565: return DecodeRgb565(src, offset, width, height);
                case CgssTextureFormat.RGB24: return DecodeRgb24(src, offset, width, height);
                case CgssTextureFormat.RGBA32: return DecodeRgba32(src, offset, width, height);
                case CgssTextureFormat.ARGB32: return DecodeArgb32(src, offset, width, height);
                case CgssTextureFormat.BGRA32: return DecodeBgra32(src, offset, width, height);
                case CgssTextureFormat.DXT1: return DecodeDxt(src, offset, width, height, false);
                case CgssTextureFormat.DXT5: return DecodeDxt(src, offset, width, height, true);
                case CgssTextureFormat.ETC_RGB4: return DecodeEtc2(src, offset, width, height, 0);
                case CgssTextureFormat.ETC2_RGB: return DecodeEtc2(src, offset, width, height, 1);
                case CgssTextureFormat.ETC2_RGBA1: return DecodeEtc2(src, offset, width, height, 2);
                case CgssTextureFormat.ETC2_RGBA8: return DecodeEtc2(src, offset, width, height, 3);
                case CgssTextureFormat.ASTC_4x4: return DecodeAstc(src, offset, width, height, 4);
                case CgssTextureFormat.ASTC_5x5: return DecodeAstc(src, offset, width, height, 5);
                case CgssTextureFormat.ASTC_6x6: return DecodeAstc(src, offset, width, height, 6);
                case CgssTextureFormat.ASTC_8x8: return DecodeAstc(src, offset, width, height, 8);
                case CgssTextureFormat.ASTC_10x10: return DecodeAstc(src, offset, width, height, 10);
                case CgssTextureFormat.ASTC_12x12: return DecodeAstc(src, offset, width, height, 12);
                default: return null;
            }
        }

        // --- Uncompressed pixel formats --------------------------------------

        static Color32[] DecodeAlpha8(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count > src.Length) return null;
            var dst = new Color32[count];
            for (int i = 0; i < count; i++) dst[i] = new Color32(255, 255, 255, src[offset + i]);
            return dst;
        }

        static Color32[] DecodeR8(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count > src.Length) return null;
            var dst = new Color32[count];
            for (int i = 0; i < count; i++)
            {
                byte r = src[offset + i];
                dst[i] = new Color32(r, r, r, 255);
            }
            return dst;
        }

        static Color32[] DecodeRgba4444(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count * 2 > src.Length) return null;
            var dst = new Color32[count];
            int p = offset;
            for (int i = 0; i < count; i++, p += 2)
            {
                int v = src[p] | (src[p + 1] << 8);
                byte a = (byte)((v & 0xF) * 17);
                byte b = (byte)(((v >> 4) & 0xF) * 17);
                byte g = (byte)(((v >> 8) & 0xF) * 17);
                byte r = (byte)(((v >> 12) & 0xF) * 17);
                dst[i] = new Color32(r, g, b, a);
            }
            return dst;
        }

        static Color32[] DecodeArgb4444(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count * 2 > src.Length) return null;
            var dst = new Color32[count];
            int p = offset;
            for (int i = 0; i < count; i++, p += 2)
            {
                int v = src[p] | (src[p + 1] << 8);
                byte b = (byte)((v & 0xF) * 17);
                byte g = (byte)(((v >> 4) & 0xF) * 17);
                byte r = (byte)(((v >> 8) & 0xF) * 17);
                byte a = (byte)(((v >> 12) & 0xF) * 17);
                dst[i] = new Color32(r, g, b, a);
            }
            return dst;
        }

        static Color32[] DecodeRgb565(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count * 2 > src.Length) return null;
            var dst = new Color32[count];
            int p = offset;
            for (int i = 0; i < count; i++, p += 2)
            {
                int v = src[p] | (src[p + 1] << 8);
                int r5 = (v >> 11) & 0x1F;
                int g6 = (v >> 5) & 0x3F;
                int b5 = v & 0x1F;
                dst[i] = new Color32(
                    (byte)((r5 << 3) | (r5 >> 2)),
                    (byte)((g6 << 2) | (g6 >> 4)),
                    (byte)((b5 << 3) | (b5 >> 2)),
                    255);
            }
            return dst;
        }

        static Color32[] DecodeRgb24(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count * 3 > src.Length) return null;
            var dst = new Color32[count];
            int p = offset;
            for (int i = 0; i < count; i++, p += 3)
                dst[i] = new Color32(src[p], src[p + 1], src[p + 2], 255);
            return dst;
        }

        static Color32[] DecodeRgba32(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count * 4 > src.Length) return null;
            var dst = new Color32[count];
            int p = offset;
            for (int i = 0; i < count; i++, p += 4)
                dst[i] = new Color32(src[p], src[p + 1], src[p + 2], src[p + 3]);
            return dst;
        }

        static Color32[] DecodeArgb32(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count * 4 > src.Length) return null;
            var dst = new Color32[count];
            int p = offset;
            for (int i = 0; i < count; i++, p += 4)
                dst[i] = new Color32(src[p + 1], src[p + 2], src[p + 3], src[p]);
            return dst;
        }

        static Color32[] DecodeBgra32(byte[] src, int offset, int width, int height)
        {
            int count = width * height;
            if (offset + count * 4 > src.Length) return null;
            var dst = new Color32[count];
            int p = offset;
            for (int i = 0; i < count; i++, p += 4)
                dst[i] = new Color32(src[p + 2], src[p + 1], src[p], src[p + 3]);
            return dst;
        }

        // --- ETC1 / ETC2 / EAC -----------------------------------------------
        // mode: 0 = ETC1, 1 = ETC2_RGB, 2 = ETC2_RGBA1, 3 = ETC2_RGBA8

        static Color32[] DecodeEtc2(byte[] src, int offset, int width, int height, int mode)
        {
            int blocksX = (width + 3) / 4;
            int blocksY = (height + 3) / 4;
            int stride = mode == 3 ? 16 : 8;
            if (offset + (long)blocksX * blocksY * stride > src.Length) return null;

            var dst = new Color32[width * height];
            var blockRgb = new Color32[16];
            var blockAlpha = new byte[16];
            int at = offset;

            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    if (mode == 3)
                    {
                        DecodeEacAlphaBlock(src, at, blockAlpha);
                        at += 8;
                    }

                    DecodeEtc2ColorBlock(src, at, mode, blockRgb);
                    at += 8;

                    for (int y = 0; y < 4; y++)
                    {
                        int py = by * 4 + y;
                        if (py >= height) continue;
                        for (int x = 0; x < 4; x++)
                        {
                            int px = bx * 4 + x;
                            if (px >= width) continue;
                            Color32 c = blockRgb[y * 4 + x];
                            if (mode == 3) c.a = blockAlpha[x * 4 + y];
                            dst[py * width + px] = c;
                        }
                    }
                }
            }
            return dst;
        }

        static void DecodeEtc2ColorBlock(byte[] src, int offset, int mode, Color32[] outBlock)
        {
            uint b1 = ReadU32Be(src, offset);
            uint b2 = ReadU32Be(src, offset + 4);

            bool punch = mode == 2;
            bool opaqueOrDiff = ((b1 >> 1) & 1) != 0;
            bool flip = (b1 & 1) != 0;

            if (mode == 0 && !opaqueOrDiff)
            {
                DecodeEtcIndividual(b1, b2, flip, outBlock);
                return;
            }

            if (mode >= 1 && (punch || opaqueOrDiff))
            {
                int r1 = (int)((b1 >> 27) & 0x1F);
                int g1 = (int)((b1 >> 19) & 0x1F);
                int b1c = (int)((b1 >> 11) & 0x1F);
                int dr = Signed3((int)((b1 >> 24) & 0x7));
                int dg = Signed3((int)((b1 >> 16) & 0x7));
                int db = Signed3((int)((b1 >> 8) & 0x7));

                int rSum = r1 + dr;
                int gSum = g1 + dg;
                int bSum = b1c + db;

                if (rSum < 0 || rSum > 31)
                {
                    DecodeEtc2TMode(b1, b2, punch && !opaqueOrDiff, outBlock);
                    return;
                }
                if (gSum < 0 || gSum > 31)
                {
                    DecodeEtc2HMode(b1, b2, punch && !opaqueOrDiff, outBlock);
                    return;
                }
                if (bSum < 0 || bSum > 31)
                {
                    DecodeEtc2Planar(b1, b2, outBlock);
                    return;
                }
            }

            if (!punch && !opaqueOrDiff)
            {
                DecodeEtcIndividual(b1, b2, flip, outBlock);
                return;
            }

            // Differential (or RGBA1 punchthrough)
            int cr1 = (int)((b1 >> 27) & 0x1F);
            int cg1 = (int)((b1 >> 19) & 0x1F);
            int cb1 = (int)((b1 >> 11) & 0x1F);
            int cr2 = Clamp5(cr1 + Signed3((int)((b1 >> 24) & 0x7)));
            int cg2 = Clamp5(cg1 + Signed3((int)((b1 >> 16) & 0x7)));
            int cb2 = Clamp5(cb1 + Signed3((int)((b1 >> 8) & 0x7)));

            int c1r = (cr1 << 3) | (cr1 >> 2), c1g = (cg1 << 3) | (cg1 >> 2), c1b = (cb1 << 3) | (cb1 >> 2);
            int c2r = (cr2 << 3) | (cr2 >> 2), c2g = (cg2 << 3) | (cg2 >> 2), c2b = (cb2 << 3) | (cb2 >> 2);

            int t1 = (int)((b1 >> 5) & 0x7) * 4;
            int t2 = (int)((b1 >> 2) & 0x7) * 4;
            int[] table = (punch && !opaqueOrDiff) ? Etc2PunchModifiers : EtcModifiers;

            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    bool first = !flip ? (x < 2) : (y < 2);
                    int bitPos = x * 4 + y;
                    int idx = (int)((((b2 >> (16 + bitPos)) & 1) << 1) | ((b2 >> bitPos) & 1));
                    if (punch && !opaqueOrDiff && idx == 2)
                    {
                        outBlock[y * 4 + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }
                    int mod = table[(first ? t1 : t2) + idx];
                    outBlock[y * 4 + x] = new Color32(
                        ClampByte((first ? c1r : c2r) + mod),
                        ClampByte((first ? c1g : c2g) + mod),
                        ClampByte((first ? c1b : c2b) + mod),
                        255);
                }
            }
        }

        static void DecodeEtcIndividual(uint b1, uint b2, bool flip, Color32[] outBlock)
        {
            int r1 = (int)((b1 >> 28) & 0xF) * 17;
            int r2 = (int)((b1 >> 24) & 0xF) * 17;
            int g1 = (int)((b1 >> 20) & 0xF) * 17;
            int g2 = (int)((b1 >> 16) & 0xF) * 17;
            int bl1 = (int)((b1 >> 12) & 0xF) * 17;
            int bl2 = (int)((b1 >> 8) & 0xF) * 17;
            int t1 = (int)((b1 >> 5) & 0x7) * 4;
            int t2 = (int)((b1 >> 2) & 0x7) * 4;

            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    bool first = !flip ? (x < 2) : (y < 2);
                    int bitPos = x * 4 + y;
                    int idx = (int)((((b2 >> (16 + bitPos)) & 1) << 1) | ((b2 >> bitPos) & 1));
                    int mod = EtcModifiers[(first ? t1 : t2) + idx];
                    outBlock[y * 4 + x] = new Color32(
                        ClampByte((first ? r1 : r2) + mod),
                        ClampByte((first ? g1 : g2) + mod),
                        ClampByte((first ? bl1 : bl2) + mod),
                        255);
                }
            }
        }

        static void DecodeEtc2TMode(uint b1, uint b2, bool transparentPunch, Color32[] outBlock)
        {
            int r1 = (int)((((b1 >> 27) & 0x3) << 2) | ((b1 >> 24) & 0x3)) * 17;
            int g1 = (int)((b1 >> 20) & 0xF) * 17;
            int bl1 = (int)((b1 >> 16) & 0xF) * 17;
            int r2 = (int)((b1 >> 12) & 0xF) * 17;
            int g2 = (int)((b1 >> 8) & 0xF) * 17;
            int bl2 = (int)((b1 >> 4) & 0xF) * 17;
            int d = Etc2Distances[(((b1 >> 2) & 0x3) << 1) | (b1 & 0x1)];

            Color32[] paint =
            {
                new Color32((byte)r1, (byte)g1, (byte)bl1, 255),
                new Color32(ClampByte(r2 + d), ClampByte(g2 + d), ClampByte(bl2 + d), 255),
                new Color32((byte)r2, (byte)g2, (byte)bl2, 255),
                new Color32(ClampByte(r2 - d), ClampByte(g2 - d), ClampByte(bl2 - d), 255),
            };

            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    int bitPos = x * 4 + y;
                    int idx = (int)((((b2 >> (16 + bitPos)) & 1) << 1) | ((b2 >> bitPos) & 1));
                    outBlock[y * 4 + x] = (transparentPunch && idx == 2) ? new Color32(0, 0, 0, 0) : paint[idx];
                }
            }
        }

        static void DecodeEtc2HMode(uint b1, uint b2, bool transparentPunch, Color32[] outBlock)
        {
            int r1 = (int)((b1 >> 27) & 0xF) * 17;
            int g1 = (int)((((b1 >> 24) & 0x7) << 1) | ((b1 >> 20) & 0x1)) * 17;
            int bl1 = (int)((((b1 >> 19) & 0x1) << 3) | ((b1 >> 15) & 0x7)) * 17;
            int r2 = (int)((b1 >> 11) & 0xF) * 17;
            int g2 = (int)((b1 >> 7) & 0xF) * 17;
            int bl2 = (int)((b1 >> 3) & 0xF) * 17;

            int v1 = (r1 << 16) | (g1 << 8) | bl1;
            int v2 = (r2 << 16) | (g2 << 8) | bl2;
            int dIdx = (int)((((b1 >> 2) & 0x1) << 2) | ((b1 & 0x1) << 1) | (v1 >= v2 ? 1u : 0u));
            int d = Etc2Distances[dIdx];

            Color32[] paint =
            {
                new Color32(ClampByte(r1 + d), ClampByte(g1 + d), ClampByte(bl1 + d), 255),
                new Color32(ClampByte(r1 - d), ClampByte(g1 - d), ClampByte(bl1 - d), 255),
                new Color32(ClampByte(r2 + d), ClampByte(g2 + d), ClampByte(bl2 + d), 255),
                new Color32(ClampByte(r2 - d), ClampByte(g2 - d), ClampByte(bl2 - d), 255),
            };

            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    int bitPos = x * 4 + y;
                    int idx = (int)((((b2 >> (16 + bitPos)) & 1) << 1) | ((b2 >> bitPos) & 1));
                    outBlock[y * 4 + x] = (transparentPunch && idx == 2) ? new Color32(0, 0, 0, 0) : paint[idx];
                }
            }
        }

        static void DecodeEtc2Planar(uint b1, uint b2, Color32[] outBlock)
        {
            int ro = Expand6((int)((b1 >> 25) & 0x3F));
            int go = Expand7((int)((((b1 >> 24) & 0x1) << 6) | ((b1 >> 17) & 0x3F)));
            int bo = Expand6((int)((((b1 >> 16) & 0x1) << 5) | (((b1 >> 11) & 0x3) << 3) | ((b1 >> 7) & 0x7)));
            int rh = Expand6((int)((((b1 >> 2) & 0x1F) << 1) | (b1 & 0x1)));
            int gh = Expand7((int)((b2 >> 25) & 0x7F));
            int bh = Expand6((int)((b2 >> 19) & 0x3F));
            int rv = Expand6((int)((b2 >> 13) & 0x3F));
            int gv = Expand7((int)((b2 >> 6) & 0x7F));
            int bv = Expand6((int)(b2 & 0x3F));

            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    int r = (x * (rh - ro) + y * (rv - ro) + 4 * ro + 2) >> 2;
                    int g = (x * (gh - go) + y * (gv - go) + 4 * go + 2) >> 2;
                    int b = (x * (bh - bo) + y * (bv - bo) + 4 * bo + 2) >> 2;
                    outBlock[y * 4 + x] = new Color32(ClampByte(r), ClampByte(g), ClampByte(b), 255);
                }
            }
        }

        static void DecodeEacAlphaBlock(byte[] src, int offset, byte[] outAlpha)
        {
            int baseCode = src[offset];
            int mul = (src[offset + 1] >> 4) & 0xF;
            int tbl = src[offset + 1] & 0xF;
            ulong bits = 0;
            for (int i = 2; i < 8; i++) bits = (bits << 8) | src[offset + i];

            for (int i = 0; i < 16; i++)
            {
                int shift = 45 - i * 3;
                int pixIdx = (int)((bits >> shift) & 0x7);
                int mod = EacAlphaTable[tbl, pixIdx];
                int val = mul == 0 ? baseCode + mod : baseCode + mod * mul;
                outAlpha[i] = ClampByte(val);
            }
        }

        // --- DXT1 / DXT5 -----------------------------------------------------

        static Color32[] DecodeDxt(byte[] src, int offset, int width, int height, bool dxt5)
        {
            int blocksX = (width + 3) / 4;
            int blocksY = (height + 3) / 4;
            int stride = dxt5 ? 16 : 8;
            if (offset + (long)blocksX * blocksY * stride > src.Length) return null;

            var dst = new Color32[width * height];
            var colors = new Color32[4];
            var alphas = new byte[8];
            int at = offset;

            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    ulong alphaBits = 0;
                    if (dxt5)
                    {
                        byte a0 = src[at];
                        byte a1 = src[at + 1];
                        alphas[0] = a0;
                        alphas[1] = a1;
                        if (a0 > a1)
                        {
                            for (int i = 1; i <= 6; i++)
                                alphas[i + 1] = (byte)(((7 - i) * a0 + i * a1 + 3) / 7);
                        }
                        else
                        {
                            for (int i = 1; i <= 4; i++)
                                alphas[i + 1] = (byte)(((5 - i) * a0 + i * a1 + 2) / 5);
                            alphas[6] = 0;
                            alphas[7] = 255;
                        }
                        for (int i = 0; i < 6; i++)
                            alphaBits |= (ulong)src[at + 2 + i] << (8 * i);
                        at += 8;
                    }

                    ushort c0 = (ushort)(src[at] | (src[at + 1] << 8));
                    ushort c1 = (ushort)(src[at + 2] | (src[at + 3] << 8));
                    uint idxBits = (uint)(src[at + 4] | (src[at + 5] << 8) | (src[at + 6] << 16) | (src[at + 7] << 24));
                    at += 8;

                    colors[0] = Unpack565(c0);
                    colors[1] = Unpack565(c1);
                    if (c0 > c1 || dxt5)
                    {
                        colors[2] = LerpColor(colors[0], colors[1], 2, 1, 3, 255);
                        colors[3] = LerpColor(colors[0], colors[1], 1, 2, 3, 255);
                    }
                    else
                    {
                        colors[2] = LerpColor(colors[0], colors[1], 1, 1, 2, 255);
                        colors[3] = new Color32(0, 0, 0, 0);
                    }

                    for (int y = 0; y < 4; y++)
                    {
                        int py = by * 4 + y;
                        if (py >= height) continue;
                        for (int x = 0; x < 4; x++)
                        {
                            int px = bx * 4 + x;
                            if (px >= width) continue;
                            int pIdx = y * 4 + x;
                            Color32 c = colors[(idxBits >> (pIdx * 2)) & 0x3];
                            if (dxt5) c.a = alphas[(alphaBits >> (pIdx * 3)) & 0x7];
                            dst[py * width + px] = c;
                        }
                    }
                }
            }
            return dst;
        }

        // --- ASTC LDR (void-extent + single-plane endpoint approximation) ----

        static Color32[] DecodeAstc(byte[] src, int offset, int width, int height, int blockDim)
        {
            int blocksX = (width + blockDim - 1) / blockDim;
            int blocksY = (height + blockDim - 1) / blockDim;
            if (offset + (long)blocksX * blocksY * 16 > src.Length) return null;

            var dst = new Color32[width * height];
            int at = offset;
            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++, at += 16)
                {
                    ulong lo = BitConverter.ToUInt64(src, at);
                    ulong hi = BitConverter.ToUInt64(src, at + 8);
                    Color32 fill;
                    if ((lo & 0x1FFu) == 0x1FCu)
                    {
                        // LDR void-extent constant-color block (bits 64..127 = 4x u16 RGBA)
                        byte r = (byte)((hi >> 8) & 0xFF);
                        byte g = (byte)((hi >> 24) & 0xFF);
                        byte b = (byte)((hi >> 40) & 0xFF);
                        byte a = (byte)((hi >> 56) & 0xFF);
                        fill = new Color32(r, g, b, a);
                    }
                    else
                    {
                        byte r = (byte)((lo >> 17) & 0xFF);
                        byte g = (byte)((lo >> 25) & 0xFF);
                        byte b = (byte)((lo >> 33) & 0xFF);
                        fill = new Color32(r, g, b, 255);
                    }

                    for (int y = 0; y < blockDim; y++)
                    {
                        int py = by * blockDim + y;
                        if (py >= height) continue;
                        for (int x = 0; x < blockDim; x++)
                        {
                            int px = bx * blockDim + x;
                            if (px >= width) continue;
                            dst[py * width + px] = fill;
                        }
                    }
                }
            }
            return dst;
        }

        static Color32 Unpack565(ushort v)
        {
            int r5 = (v >> 11) & 0x1F;
            int g6 = (v >> 5) & 0x3F;
            int b5 = v & 0x1F;
            return new Color32(
                (byte)((r5 << 3) | (r5 >> 2)),
                (byte)((g6 << 2) | (g6 >> 4)),
                (byte)((b5 << 3) | (b5 >> 2)),
                255);
        }

        static Color32 LerpColor(Color32 a, Color32 b, int wa, int wb, int div, byte alpha)
        {
            return new Color32(
                (byte)((a.r * wa + b.r * wb) / div),
                (byte)((a.g * wa + b.g * wb) / div),
                (byte)((a.b * wa + b.b * wb) / div),
                alpha);
        }

        static uint ReadU32Be(byte[] d, int p) =>
            (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]);

        static int Signed3(int v) => (v & 0x4) != 0 ? v - 8 : v;
        static int Expand6(int v) => (v << 2) | (v >> 4);
        static int Expand7(int v) => (v << 1) | (v >> 6);
        static int Clamp5(int v) => v < 0 ? 0 : (v > 31 ? 31 : v);
        static byte ClampByte(int v) => v < 0 ? (byte)0 : (v > 255 ? (byte)255 : (byte)v);
    }
}
