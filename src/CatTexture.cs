using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace MochiCatPet
{
    public enum CatExpression
    {
        Idle = 0,
        Blink = 1,
        Happy = 2,
        Dizzy = 3,
        Sleep = 4,
        Surprised = 5
    }

    public sealed class PremulTexture
    {
        public readonly int Width;
        public readonly int Height;
        // Premultiplied BGRA packed as uint: (A<<24)|(R<<16)|(G<<8)|B
        public readonly uint[] Pixels;
        public readonly byte[] Alpha;

        public PremulTexture(int width, int height, uint[] pixels, byte[] alpha)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
            Alpha = alpha;
        }

        private static Bitmap LoadBitmapUnlocked(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            using (MemoryStream ms = new MemoryStream(bytes))
            using (Image img = Image.FromStream(ms))
            {
                Bitmap copy = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(copy))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(img, 0, 0, img.Width, img.Height);
                }
                return copy;
            }
        }

        public static PremulTexture LoadFromFile(string path)
        {
            using (Bitmap bmp = LoadBitmapUnlocked(path))
            {
                return FromArgbBitmap(bmp, false);
            }
        }

        /// <summary>
        /// Loads any custom skin image (PNG/JPG/BMP/GIF), optionally removes solid uniform outer background
        /// on opaque JPGs, tightly crops transparent whitespace, scales to a crisp working resolution,
        /// adds safe transparent padding, and bleeds foreground RGB into fringe pixels for crisp jelly warping.
        /// </summary>
        public static PremulTexture LoadAndPrepareSkin(string path)
        {
            using (Bitmap src = LoadBitmapUnlocked(path))
            {
                int w = src.Width;
                int h = src.Height;
                byte[] raw = ExtractBgraBytes(src);

                // 1. If image is fully opaque with uniform corner color (e.g. white-background JPG),
                //    flood-fill the outer solid background transparent while keeping enclosed white faces!
                bool hasTransparency = false;
                for (int i = 3; i < raw.Length; i += 4)
                {
                    if (raw[i] < 245) { hasTransparency = true; break; }
                }
                if (!hasTransparency && w >= 16 && h >= 16)
                {
                    TryRemoveUniformOuterBackground(raw, w, h);
                }

                // 2. Find tight non-transparent bounding box
                int minX = w, minY = h, maxX = -1, maxY = -1;
                for (int y = 0; y < h; y++)
                {
                    int row = y * w * 4;
                    for (int x = 0; x < w; x++)
                    {
                        if (raw[row + x * 4 + 3] >= 16)
                        {
                            if (x < minX) minX = x;
                            if (y < minY) minY = y;
                            if (x > maxX) maxX = x;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
                if (maxX < minX || maxY < minY)
                {
                    minX = 0; minY = 0; maxX = w - 1; maxY = h - 1;
                }

                int cropW = maxX - minX + 1;
                int cropH = maxY - minY + 1;

                // Copy processed bytes back to a cropped bitmap
                using (Bitmap cropped = new Bitmap(cropW, cropH, PixelFormat.Format32bppArgb))
                {
                    BitmapData bd = cropped.LockBits(new Rectangle(0, 0, cropW, cropH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        for (int y = 0; y < cropH; y++)
                        {
                            int srcOffset = ((minY + y) * w + minX) * 4;
                            Marshal.Copy(raw, srcOffset, IntPtr.Add(bd.Scan0, y * bd.Stride), cropW * 4);
                        }
                    }
                    finally
                    {
                        cropped.UnlockBits(bd);
                    }

                    // 3. Scale cleanly to <= 440px max dimension and add proportional transparent margin
                    const int maxSide = 440;
                    int dstW = cropW;
                    int dstH = cropH;
                    if (dstW > maxSide || dstH > maxSide)
                    {
                        float s = (float)maxSide / (float)Math.Max(dstW, dstH);
                        dstW = Math.Max(16, (int)Math.Round(dstW * s));
                        dstH = Math.Max(16, (int)Math.Round(dstH * s));
                    }

                    int pad = Math.Max(12, (int)Math.Round(Math.Max(dstW, dstH) * 0.036f));
                    int finalW = dstW + pad * 2;
                    int finalH = dstH + pad * 2;

                    using (Bitmap padded = new Bitmap(finalW, finalH, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(padded))
                        {
                            g.Clear(Color.Transparent);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.HighQuality;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(cropped, pad, pad, dstW, dstH);
                        }
                        return FromArgbBitmap(padded, true);
                    }
                }
            }
        }

        private static void TryRemoveUniformOuterBackground(byte[] raw, int w, int h)
        {
            int[] corners = new int[]
            {
                0,
                (w - 1) * 4,
                ((h - 1) * w) * 4,
                ((h - 1) * w + (w - 1)) * 4
            };
            byte b0 = raw[corners[0] + 0];
            byte g0 = raw[corners[0] + 1];
            byte r0 = raw[corners[0] + 2];

            // Verify at least 3 corners match within tolerance (avoid stripping real photos)
            int matchingCorners = 0;
            for (int c = 0; c < 4; c++)
            {
                int diff = Math.Abs(raw[corners[c] + 0] - b0) +
                           Math.Abs(raw[corners[c] + 1] - g0) +
                           Math.Abs(raw[corners[c] + 2] - r0);
                if (diff <= 45) matchingCorners++;
            }
            if (matchingCorners < 3) return;

            bool[] visited = new bool[w * h];
            Queue<int> q = new Queue<int>(w * 4);
            for (int x = 0; x < w; x++)
            {
                EnqueueIfBg(x, 0, w, raw, visited, q, b0, g0, r0);
                EnqueueIfBg(x, h - 1, w, raw, visited, q, b0, g0, r0);
            }
            for (int y = 1; y < h - 1; y++)
            {
                EnqueueIfBg(0, y, w, raw, visited, q, b0, g0, r0);
                EnqueueIfBg(w - 1, y, w, raw, visited, q, b0, g0, r0);
            }

            int cleared = 0;
            while (q.Count > 0)
            {
                int idx = q.Dequeue();
                raw[idx * 4 + 3] = 0;
                cleared++;
                int x = idx % w;
                int y = idx / w;
                if (x > 0) EnqueueIfBg(x - 1, y, w, raw, visited, q, b0, g0, r0);
                if (x + 1 < w) EnqueueIfBg(x + 1, y, w, raw, visited, q, b0, g0, r0);
                if (y > 0) EnqueueIfBg(x, y - 1, w, raw, visited, q, b0, g0, r0);
                if (y + 1 < h) EnqueueIfBg(x, y + 1, w, raw, visited, q, b0, g0, r0);
            }

            // Safety: if flood-fill accidentally cleared >94% of the image, revert!
            if (cleared > (int)(w * h * 0.94))
            {
                for (int i = 3; i < raw.Length; i += 4) raw[i] = 255;
            }
        }

        private static void EnqueueIfBg(int x, int y, int w, byte[] raw, bool[] visited, Queue<int> q, byte b0, byte g0, byte r0)
        {
            int idx = y * w + x;
            if (visited[idx]) return;
            int o = idx * 4;
            int diff = Math.Abs(raw[o + 0] - b0) + Math.Abs(raw[o + 1] - g0) + Math.Abs(raw[o + 2] - r0);
            if (diff <= 48)
            {
                visited[idx] = true;
                q.Enqueue(idx);
            }
        }

        private static byte[] ExtractBgraBytes(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] raw = new byte[w * h * 4];
                if (data.Stride == w * 4)
                {
                    Marshal.Copy(data.Scan0, raw, 0, raw.Length);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), raw, y * w * 4, w * 4);
                    }
                }
                return raw;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        private static PremulTexture FromArgbBitmap(Bitmap bmp, bool bleedRgbFringe)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            byte[] raw = ExtractBgraBytes(bmp);

            if (bleedRgbFringe)
            {
                // Bleed nearest opaque neighbor RGB into 1px transparent fringe so bilinear sampling has zero dark halos
                byte[] copy = (byte[])raw.Clone();
                for (int y = 1; y < h - 1; y++)
                {
                    for (int x = 1; x < w - 1; x++)
                    {
                        int o = (y * w + x) * 4;
                        if (copy[o + 3] > 0) continue;
                        int sr = 0, sg = 0, sb = 0, cnt = 0;
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dy == 0) continue;
                                int no = ((y + dy) * w + (x + dx)) * 4;
                                if (copy[no + 3] >= 24)
                                {
                                    sb += copy[no + 0];
                                    sg += copy[no + 1];
                                    sr += copy[no + 2];
                                    cnt++;
                                }
                            }
                        }
                        if (cnt > 0)
                        {
                            raw[o + 0] = (byte)(sb / cnt);
                            raw[o + 1] = (byte)(sg / cnt);
                            raw[o + 2] = (byte)(sr / cnt);
                        }
                    }
                }
            }

            int count = w * h;
            uint[] pixels = new uint[count];
            byte[] alpha = new byte[count];
            for (int i = 0; i < count; i++)
            {
                int o = i * 4;
                uint b = raw[o + 0];
                uint g = raw[o + 1];
                uint r = raw[o + 2];
                uint a = raw[o + 3];
                alpha[i] = (byte)a;
                uint pb = (b * a + 127) / 255;
                uint pg = (g * a + 127) / 255;
                uint pr = (r * a + 127) / 255;
                pixels[i] = (a << 24) | (pr << 16) | (pg << 8) | pb;
            }
            return new PremulTexture(w, h, pixels, alpha);
        }

        public byte SampleAlpha(float u, float v)
        {
            if (u < 0f || u >= 1f || v < 0f || v >= 1f) return 0;
            int x = (int)(u * (Width - 1));
            int y = (int)(v * (Height - 1));
            return Alpha[y * Width + x];
        }
    }

    public sealed class CatTextureSet
    {
        public readonly PremulTexture[] Expressions = new PremulTexture[6];
        public readonly float AspectRatio; // Height / Width
        public readonly bool SupportsCheekBlush;

        public CatTextureSet(PremulTexture[] exprs, bool supportsCheekBlush)
        {
            Expressions = exprs;
            AspectRatio = (float)exprs[0].Height / (float)exprs[0].Width;
            SupportsCheekBlush = supportsCheekBlush;
        }

        public static CatTextureSet FromSingleTexture(PremulTexture tex, bool supportsCheekBlush)
        {
            PremulTexture[] list = new PremulTexture[6];
            for (int i = 0; i < 6; i++) list[i] = tex;
            return new CatTextureSet(list, supportsCheekBlush);
        }

        public PremulTexture Get(CatExpression expr, bool dynamicEnabled)
        {
            if (!dynamicEnabled) return Expressions[0];
            PremulTexture t = Expressions[(int)expr];
            return t != null ? t : Expressions[0];
        }

        public static CatTextureSet LoadExpressionFolder(string dir, string prefix, bool supportsCheekBlush)
        {
            string[] names = new string[] { "idle.png", "blink.png", "happy.png", "dizzy.png", "sleep.png", "surprised.png" };
            string idlePath = Path.Combine(dir, prefix + names[0]);
            if (!File.Exists(idlePath))
            {
                idlePath = Path.Combine(dir, "cat_original.png");
            }
            PremulTexture idle = PremulTexture.LoadFromFile(idlePath);
            PremulTexture[] list = new PremulTexture[6];
            list[0] = idle;

            for (int i = 1; i < names.Length; i++)
            {
                string p = Path.Combine(dir, prefix + names[i]);
                if (File.Exists(p))
                {
                    PremulTexture t = PremulTexture.LoadFromFile(p);
                    list[i] = (t.Width == idle.Width && t.Height == idle.Height) ? t : idle;
                }
                else
                {
                    list[i] = idle;
                }
            }
            return new CatTextureSet(list, supportsCheekBlush);
        }

        public static CatTextureSet Load(string assetsDir)
        {
            return LoadExpressionFolder(assetsDir, "cat_", true);
        }
    }
}
