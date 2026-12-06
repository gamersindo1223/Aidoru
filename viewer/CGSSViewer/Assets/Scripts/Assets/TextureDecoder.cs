using System;
using UnityEngine;

namespace CGSSViewer.Assets
{
    /// <summary>
    /// Decodes the texture payloads CGSS ships, which the player cannot decode
    /// itself: every idol texture is ETC1 or RGB565, and Unity refuses ETC in a
    /// Standalone build, so a runtime-loaded texture comes back white.
    ///
    /// The ETC1 path is a direct port of <c>viewer/etc1.py</c>, which was
    /// verified pixel-for-pixel against the Editor's own decode of the same
    /// bundle. Two details are easy to get wrong and are called out where they
    /// matter: the two index bits of a pixel live in separate 16-bit planes,
    /// and those planes are ordered column-major.
    /// </summary>
    public static class TextureDecoder
    {
        public const int FormatRgb565 = 7;
        public const int FormatRgb24 = 3;
        public const int FormatRgba32 = 4;
        public const int FormatArgb32 = 5;
        public const int FormatEtcRgb4 = 34;

        static readonly int[] Modifiers =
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

        /// <summary>Bytes one pixel of <paramref name="format"/> occupies, or 0 if unsupported.</summary>
        public static int BitsPerPixel(int format)
        {
            switch (format)
            {
                case FormatEtcRgb4: return 4;
                case FormatRgb565: return 16;
                case FormatRgb24: return 24;
                case FormatRgba32:
                case FormatArgb32: return 32;
                default: return 0;
            }
        }

        /// <summary>
        /// Decodes <paramref name="src"/> into a bottom-up RGBA32 buffer, which
        /// is the order <c>Texture2D.SetPixels32</c> expects.
        /// </summary>
        public static Color32[] Decode(byte[] src, int offset, int width, int height, int format)
        {
            switch (format)
            {
                case FormatEtcRgb4: return DecodeEtc1(src, offset, width, height);
                case FormatRgb565: return DecodeRgb565(src, offset, width, height);
                case FormatRgb24: return DecodeRgb24(src, offset, width, height);
                case FormatRgba32: return DecodeRgba32(src, offset, width, height);
                case FormatArgb32: return DecodeArgb32(src, offset, width, height);
                default: return null;
            }
        }

        public static Color32[] DecodeEtc1(byte[] src, int offset, int width, int height)
        {
            var pixels = new Color32[width * height];
            int blocksX = (width + 3) / 4;
            int blocksY = (height + 3) / 4;
            int at = offset;

            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    if (at + 8 > src.Length) return pixels;
                    uint block1 = ReadU32Be(src, at);
                    uint block2 = ReadU32Be(src, at + 4);
                    at += 8;

                    bool differential = ((block1 >> 1) & 1) != 0;
                    int flip = (int)(block1 & 1);
                    int table1 = (int)((block1 >> 5) & 0x7);
                    int table2 = (int)((block1 >> 2) & 0x7);

                    int r1, g1, b1, r2, g2, b2;
                    if (differential)
                    {
                        r1 = (int)((block1 >> 27) & 0x1F);
                        g1 = (int)((block1 >> 19) & 0x1F);
                        b1 = (int)((block1 >> 11) & 0x1F);
                        r2 = Clamp5(r1 + Sign3((int)((block1 >> 24) & 0x7)));
                        g2 = Clamp5(g1 + Sign3((int)((block1 >> 16) & 0x7)));
                        b2 = Clamp5(b1 + Sign3((int)((block1 >> 8) & 0x7)));

                        r1 = (r1 << 3) | (r1 >> 2);
                        g1 = (g1 << 3) | (g1 >> 2);
                        b1 = (b1 << 3) | (b1 >> 2);
                        r2 = (r2 << 3) | (r2 >> 2);
                        g2 = (g2 << 3) | (g2 >> 2);
                        b2 = (b2 << 3) | (b2 >> 2);
                    }
                    else
                    {
                        r1 = ((int)((block1 >> 28) & 0xF)) * 17;
                        r2 = ((int)((block1 >> 24) & 0xF)) * 17;
                        g1 = ((int)((block1 >> 20) & 0xF)) * 17;
                        g2 = ((int)((block1 >> 16) & 0xF)) * 17;
                        b1 = ((int)((block1 >> 12) & 0xF)) * 17;
                        b2 = ((int)((block1 >> 8) & 0xF)) * 17;
                    }

                    for (int y = 0; y < 4; y++)
                    {
                        int row = (by * 4 + y) * width + bx * 4;
                        for (int x = 0; x < 4; x++)
                        {
                            // flip 0 splits the block into left/right halves,
                            // flip 1 into top/bottom; the left or top half is
                            // subblock 1.
                            bool first = flip == 0 ? x < 2 : y < 2;

                            // The high bit of every index sits in bits 31..16 and
                            // the low bit in bits 15..0, both column-major.
                            int p = x * 4 + y;
                            int index = (int)((((block2 >> (16 + p)) & 1) << 1) |
                                              ((block2 >> p) & 1));

                            int modifier = Modifiers[(first ? table1 : table2) * 4 + index];
                            var color = new Color32(
                                Clamp255((first ? r1 : r2) + modifier),
                                Clamp255((first ? g1 : g2) + modifier),
                                Clamp255((first ? b1 : b2) + modifier),
                                255);
                            pixels[row + x] = color;
                        }
                    }
                }
            }
            return pixels;
        }

        public static Color32[] DecodeRgb565(byte[] src, int offset, int width, int height)
        {
            var pixels = new Color32[width * height];
            int at = offset;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (at + 2 > src.Length) break;
                int packed = src[at] | src[at + 1] << 8;
                at += 2;
                int r = (packed >> 11) & 0x1F;
                int g = (packed >> 5) & 0x3F;
                int b = packed & 0x1F;
                pixels[i] = new Color32(
                    (byte)((r << 3) | (r >> 2)),
                    (byte)((g << 2) | (g >> 4)),
                    (byte)((b << 3) | (b >> 2)),
                    255);
            }
            return pixels;
        }

        public static Color32[] DecodeRgb24(byte[] src, int offset, int width, int height)
        {
            var pixels = new Color32[width * height];
            int at = offset;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (at + 3 > src.Length) break;
                pixels[i] = new Color32(src[at + 2], src[at + 1], src[at], 255);
                at += 3;
            }
            return pixels;
        }

        public static Color32[] DecodeRgba32(byte[] src, int offset, int width, int height)
        {
            var pixels = new Color32[width * height];
            int at = offset;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (at + 4 > src.Length) break;
                pixels[i] = new Color32(src[at], src[at + 1], src[at + 2], src[at + 3]);
                at += 4;
            }
            return pixels;
        }

        public static Color32[] DecodeArgb32(byte[] src, int offset, int width, int height)
        {
            var pixels = new Color32[width * height];
            int at = offset;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (at + 4 > src.Length) break;
                pixels[i] = new Color32(src[at + 1], src[at + 2], src[at + 3], src[at]);
                at += 4;
            }
            return pixels;
        }

        static uint ReadU32Be(byte[] d, int p)
        {
            return (uint)(d[p] << 24 | d[p + 1] << 16 | d[p + 2] << 8 | d[p + 3]);
        }

        static int Sign3(int v)
        {
            return (v & 0x4) != 0 ? v - 8 : v;
        }

        static int Clamp5(int v)
        {
            return v < 0 ? 0 : (v > 31 ? 31 : v);
        }

        static byte Clamp255(int v)
        {
            return (byte)(v < 0 ? 0 : (v > 255 ? 255 : v));
        }
    }
}
