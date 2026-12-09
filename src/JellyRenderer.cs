using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace MochiCatPet
{
    public sealed class JellyRenderer : IDisposable
    {
        public int CanvasSize { get; private set; }
        public IntPtr MemDC { get { return _memDC; } }

        private IntPtr _memDC;
        private IntPtr _hBitmap;
        private IntPtr _oldBitmap;
        private IntPtr _pixelBits;

        // Track dirty rect from previous frame for instant zero-waste clear
        private int _prevMinX, _prevMinY, _prevMaxX, _prevMaxY;
        private bool _hasPrevDirty;

        public JellyRenderer(int canvasSize)
        {
            AllocateSurface(canvasSize);
        }

        public void ResizeIfNeeded(int requiredSize)
        {
            int target = ((requiredSize + 15) / 16) * 16;
            if (target < 400) target = 400;
            if (target > 768) target = 768;
            if (target != CanvasSize)
            {
                FreeSurface();
                AllocateSurface(target);
            }
        }

        private void AllocateSurface(int size)
        {
            CanvasSize = size;
            IntPtr screenDC = Win32.GetDC(IntPtr.Zero);
            try
            {
                _memDC = Win32.CreateCompatibleDC(screenDC);
                Win32.BITMAPINFO bmi = new Win32.BITMAPINFO();
                bmi.bmiHeader.biSize = (uint)Marshal.SizeOf(typeof(Win32.BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = size;
                bmi.bmiHeader.biHeight = -size; // Top-down 32bpp premultiplied BGRA
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = Win32.BI_RGB;

                _hBitmap = Win32.CreateDIBSection(
                    screenDC,
                    ref bmi,
                    Win32.DIB_RGB_COLORS,
                    out _pixelBits,
                    IntPtr.Zero,
                    0);
                _oldBitmap = Win32.SelectObject(_memDC, _hBitmap);
            }
            finally
            {
                Win32.ReleaseDC(IntPtr.Zero, screenDC);
            }
            _hasPrevDirty = false;
            ClearAll();
        }

        private void FreeSurface()
        {
            if (_memDC != IntPtr.Zero)
            {
                if (_oldBitmap != IntPtr.Zero)
                {
                    Win32.SelectObject(_memDC, _oldBitmap);
                    _oldBitmap = IntPtr.Zero;
                }
                if (_hBitmap != IntPtr.Zero)
                {
                    Win32.DeleteObject(_hBitmap);
                    _hBitmap = IntPtr.Zero;
                }
                Win32.DeleteDC(_memDC);
                _memDC = IntPtr.Zero;
            }
            _pixelBits = IntPtr.Zero;
        }

        public void Dispose()
        {
            FreeSurface();
        }

        private unsafe void ClearAll()
        {
            if (_pixelBits == IntPtr.Zero) return;
            ulong* p = (ulong*)_pixelBits;
            int count = (CanvasSize * CanvasSize) >> 1;
            for (int i = 0; i < count; i++) p[i] = 0;
        }

        private unsafe void ClearPreviousDirty()
        {
            if (!_hasPrevDirty)
            {
                ClearAll();
                return;
            }
            uint* dst = (uint*)_pixelBits;
            int w = CanvasSize;
            int x0 = Math.Max(0, _prevMinX);
            int y0 = Math.Max(0, _prevMinY);
            int x1 = Math.Min(w - 1, _prevMaxX);
            int y1 = Math.Min(w - 1, _prevMaxY);
            for (int y = y0; y <= y1; y++)
            {
                uint* row = dst + y * w + x0;
                int len = x1 - x0 + 1;
                for (int i = 0; i < len; i++) row[i] = 0;
            }
        }

        public unsafe void Render(
            SoftBodyMesh mesh,
            PremulTexture tex,
            ParticleSystem particles,
            int winOriginX,
            int winOriginY,
            float blushAmount,
            float shadowFloorY,
            bool showShadow,
            float dissolveProgress)
        {
            if (_pixelBits == IntPtr.Zero) return;

            ClearPreviousDirty();

            int w = CanvasSize;
            int h = CanvasSize;
            uint* dst = (uint*)_pixelBits;

            int dirtyMinX = w, dirtyMinY = h, dirtyMaxX = -1, dirtyMaxY = -1;

            // 1. Soft elliptical contact ground shadow underneath the wum (fades smoothly during dissolve)
            if (showShadow && dissolveProgress < 0.95f)
            {
                float heightAboveFloor = shadowFloorY - mesh.MaxY;
                if (heightAboveFloor < mesh.PetHeight * 1.45f)
                {
                    float hNorm = Math.Max(0f, heightAboveFloor) / (mesh.PetHeight * 1.45f);
                    float shadowAlpha = (1f - hNorm) * (1f - hNorm) * 58f * (1f - dissolveProgress);
                    if (shadowAlpha > 2f)
                    {
                        float scx = mesh.ComX - winOriginX;
                        float scy = shadowFloorY - winOriginY - 2f;
                        float srx = (mesh.MaxX - mesh.MinX) * (0.42f + 0.14f * hNorm);
                        float sry = Math.Max(5f, mesh.PetHeight * (0.068f + 0.025f * hNorm));
                        DrawSoftShadow(dst, w, h, scx, scy, srx, sry, shadowAlpha,
                            ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                    }
                }
            }

            // 2. Render deformed soft-body wum mesh using symmetric 4-triangle diamond quad split!
            if (dissolveProgress < 1.0f)
            {
                fixed (uint* texPtr = tex.Pixels)
                {
                    int tw = tex.Width;
                    int th = tex.Height;
                    QuadCell[] quads = mesh.Quads;
                    float[] mx = mesh.X;
                    float[] my = mesh.Y;
                    float[] mu = mesh.U;
                    float[] mv = mesh.V;

                    for (int qi = 0; qi < quads.Length; qi++)
                    {
                        QuadCell q = quads[qi];
                        float x0 = mx[q.V00] - winOriginX, y0 = my[q.V00] - winOriginY;
                        float x1 = mx[q.V10] - winOriginX, y1 = my[q.V10] - winOriginY;
                        float x2 = mx[q.V11] - winOriginX, y2 = my[q.V11] - winOriginY;
                        float x3 = mx[q.V01] - winOriginX, y3 = my[q.V01] - winOriginY;

                        float u0 = mu[q.V00], v0 = mv[q.V00];
                        float u1 = mu[q.V10], v1 = mv[q.V10];
                        float u2 = mu[q.V11], v2 = mv[q.V11];
                        float u3 = mu[q.V01], v3 = mv[q.V01];

                        float xm = 0.25f * (x0 + x1 + x2 + x3);
                        float ym = 0.25f * (y0 + y1 + y2 + y3);
                        float um = 0.25f * (u0 + u1 + u2 + u3);
                        float vm = 0.25f * (v0 + v1 + v2 + v3);

                        RasterizeTri(dst, w, h, texPtr, tw, th,
                            x0, y0, u0, v0, x1, y1, u1, v1, xm, ym, um, vm, blushAmount, dissolveProgress,
                            ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                        RasterizeTri(dst, w, h, texPtr, tw, th,
                            x1, y1, u1, v1, x2, y2, u2, v2, xm, ym, um, vm, blushAmount, dissolveProgress,
                            ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                        RasterizeTri(dst, w, h, texPtr, tw, th,
                            x2, y2, u2, v2, x3, y3, u3, v3, xm, ym, um, vm, blushAmount, dissolveProgress,
                            ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                        RasterizeTri(dst, w, h, texPtr, tw, th,
                            x3, y3, u3, v3, x0, y0, u0, v0, xm, ym, um, vm, blushAmount, dissolveProgress,
                            ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                    }
                }
            }

            // 3. Render adorable procedural particles (hearts, sparkles, sweatdrops, Zzz, puffs, dissolve powder!)
            if (particles != null && particles.Items.Count > 0)
            {
                List<Particle> items = particles.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    Particle p = items[i];
                    float t = p.Age / p.Life;
                    float fade;
                    float sz;
                    if (p.Kind == ParticleKind.Powder)
                    {
                        fade = t < 0.08f ? (t / 0.08f) : (1f - (t - 0.08f) / 0.92f);
                        fade = fade * fade; // delicate silky fade-out
                        sz = p.Size * (1.0f - 0.45f * t);
                    }
                    else
                    {
                        fade = t < 0.16f ? (t / 0.16f) : (1f - (t - 0.16f) / 0.84f);
                        float pop = t < 0.18f ? (0.55f + 0.55f * (t / 0.18f)) : (1.05f - 0.15f * t);
                        sz = p.Size * pop;
                    }
                    if (fade <= 0.01f) continue;
                    float px = p.X - winOriginX;
                    float py = p.Y - winOriginY;

                    switch (p.Kind)
                    {
                        case ParticleKind.Heart:
                            DrawHeart(dst, w, h, px, py, sz, p.R, p.G, p.B, fade,
                                ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                            break;
                        case ParticleKind.Sparkle:
                            DrawSparkle(dst, w, h, px, py, sz, p.R, p.G, p.B, fade,
                                ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                            break;
                        case ParticleKind.Sweatdrop:
                            DrawSweatdrop(dst, w, h, px, py, sz, p.R, p.G, p.B, fade,
                                ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                            break;
                        case ParticleKind.SleepZ:
                            DrawSleepZ(dst, w, h, px, py, sz, p.R, p.G, p.B, fade,
                                ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                            break;
                        case ParticleKind.Puff:
                            DrawPuff(dst, w, h, px, py, sz * (0.7f + 0.7f * t), p.R, p.G, p.B, fade * 0.72f,
                                ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                            break;
                        case ParticleKind.Powder:
                            DrawPowderGrain(dst, w, h, px, py, sz, p.R, p.G, p.B, fade,
                                ref dirtyMinX, ref dirtyMinY, ref dirtyMaxX, ref dirtyMaxY);
                            break;
                    }
                }
            }

            if (dirtyMaxX >= dirtyMinX && dirtyMaxY >= dirtyMinY)
            {
                _prevMinX = Math.Max(0, dirtyMinX - 2);
                _prevMinY = Math.Max(0, dirtyMinY - 2);
                _prevMaxX = Math.Min(w - 1, dirtyMaxX + 2);
                _prevMaxY = Math.Min(h - 1, dirtyMaxY + 2);
                _hasPrevDirty = true;
            }
            else
            {
                _hasPrevDirty = false;
            }
        }

        public static float EvaluateDissolveThreshold(float u, float v)
        {
            // Organic multi-scale speckled dissolve threshold in [0, 1]:
            // sweeps diagonally from upper-right ear down to lower-left with crumbly powder noise!
            int gx1 = (int)(u * 34f);
            int gy1 = (int)(v * 34f);
            uint h1 = (uint)(gx1 * 374761393 + gy1 * 668265263);
            h1 = (h1 ^ (h1 >> 13)) * 1274126177u;
            float coarse = ((h1 ^ (h1 >> 16)) & 0xFFFFu) / 65535.0f;

            int gx2 = (int)(u * 92f);
            int gy2 = (int)(v * 92f);
            uint h2 = (uint)(gx2 * 2246822519u + gy2 * 3266489917u);
            h2 = (h2 ^ (h2 >> 15)) * 668265263u;
            float fine = ((h2 ^ (h2 >> 13)) & 0xFFFFu) / 65535.0f;

            float noise = coarse * 0.62f + fine * 0.38f;
            float sweep = (1.0f - u) * 0.50f + v * 0.50f;
            return sweep * 0.56f + noise * 0.44f;
        }

        private static unsafe void RasterizeTri(
            uint* dst, int w, int h,
            uint* tex, int tw, int th,
            float x0, float y0, float u0, float v0,
            float x1, float y1, float u1, float v1,
            float x2, float y2, float u2, float v2,
            float blushAmount,
            float dissolveProgress,
            ref int dirtyMinX, ref int dirtyMinY, ref int dirtyMaxX, ref int dirtyMaxY)
        {
            float denom = (x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0);
            if (Math.Abs(denom) < 0.05f) return;

            // Ensure consistent winding for inside test
            if (denom < 0f)
            {
                float tx = x1; x1 = x2; x2 = tx;
                float ty = y1; y1 = y2; y2 = ty;
                float tu = u1; u1 = u2; u2 = tu;
                float tv = v1; v1 = v2; v2 = tv;
                denom = -denom;
            }

            float minXf = Math.Min(x0, Math.Min(x1, x2));
            float maxXf = Math.Max(x0, Math.Max(x1, x2));
            float minYf = Math.Min(y0, Math.Min(y1, y2));
            float maxYf = Math.Max(y0, Math.Max(y1, y2));

            int minX = Math.Max(0, (int)Math.Floor(minXf));
            int maxX = Math.Min(w - 1, (int)Math.Ceiling(maxXf));
            int minY = Math.Max(0, (int)Math.Floor(minYf));
            int maxY = Math.Min(h - 1, (int)Math.Ceiling(maxYf));
            if (minX > maxX || minY > maxY) return;

            if (minX < dirtyMinX) dirtyMinX = minX;
            if (minY < dirtyMinY) dirtyMinY = minY;
            if (maxX > dirtyMaxX) dirtyMaxX = maxX;
            if (maxY > dirtyMaxY) dirtyMaxY = maxY;

            float invDenom = 1.0f / denom;
            float e01_dx = y0 - y1, e01_dy = x1 - x0;
            float e12_dx = y1 - y2, e12_dy = x2 - x1;
            float e20_dx = y2 - y0, e20_dy = x0 - x2;

            // Slight bias keeps shared edges watertight with zero hairline cracks between sub-triangles
            float eps = -0.0005f * denom;
            float twM1 = tw - 1.001f;
            float thM1 = th - 1.001f;
            bool doBlush = blushAmount > 0.015f;
            bool doDissolve = dissolveProgress > 0.001f;

            for (int py = minY; py <= maxY; py++)
            {
                float fy = py + 0.5f;
                float fx0 = minX + 0.5f;

                float w0 = (fx0 - x1) * e12_dx + (fy - y1) * e12_dy;
                float w1 = (fx0 - x2) * e20_dx + (fy - y2) * e20_dy;
                float w2 = (fx0 - x0) * e01_dx + (fy - y0) * e01_dy;

                uint* rowPtr = dst + py * w;

                for (int px = minX; px <= maxX; px++)
                {
                    if (w0 >= eps && w1 >= eps && w2 >= eps)
                    {
                        float b0 = w0 * invDenom;
                        float b1 = w1 * invDenom;
                        float b2 = 1.0f - b0 - b1;

                        float u = b0 * u0 + b1 * u1 + b2 * u2;
                        float v = b0 * v0 + b1 * v1 + b2 * v2;

                        if (u >= 0f && u <= 1f && v >= 0f && v <= 1f)
                        {
                            float dissolveAlphaMul = 1.0f;
                            if (doDissolve)
                            {
                                float thVal = EvaluateDissolveThreshold(u, v);
                                if (thVal < dissolveProgress)
                                {
                                    w0 += e12_dx;
                                    w1 += e20_dx;
                                    w2 += e01_dx;
                                    continue;
                                }
                                float margin = thVal - dissolveProgress;
                                if (margin < 0.075f)
                                {
                                    dissolveAlphaMul = margin / 0.075f;
                                }
                            }

                            float tx = u * twM1;
                            float ty = v * thM1;
                            int ix = (int)tx;
                            int iy = (int)ty;
                            float fx = tx - ix;
                            float fyT = ty - iy;
                            int ix1 = ix + 1;
                            if (ix1 >= tw) ix1 = tw - 1;
                            int iy1 = iy + 1;
                            if (iy1 >= th) iy1 = th - 1;

                            int r0 = iy * tw;
                            int r1 = iy1 * tw;
                            uint c00 = tex[r0 + ix];
                            uint c10 = tex[r0 + ix1];
                            uint c01 = tex[r1 + ix];
                            uint c11 = tex[r1 + ix1];

                            // Fast skip when all 4 neighbors are transparent
                            if (((c00 | c10 | c01 | c11) & 0xFF000000u) != 0)
                            {
                                float w00 = (1f - fx) * (1f - fyT);
                                float w10 = fx * (1f - fyT);
                                float w01 = (1f - fx) * fyT;
                                float w11 = fx * fyT;

                                float sa =
                                    ((c00 >> 24) & 0xFFu) * w00 +
                                    ((c10 >> 24) & 0xFFu) * w10 +
                                    ((c01 >> 24) & 0xFFu) * w01 +
                                    ((c11 >> 24) & 0xFFu) * w11;

                                if (sa >= 0.5f)
                                {
                                    float sr =
                                        ((c00 >> 16) & 0xFFu) * w00 +
                                        ((c10 >> 16) & 0xFFu) * w10 +
                                        ((c01 >> 16) & 0xFFu) * w01 +
                                        ((c11 >> 16) & 0xFFu) * w11;
                                    float sg =
                                        ((c00 >> 8) & 0xFFu) * w00 +
                                        ((c10 >> 8) & 0xFFu) * w10 +
                                        ((c01 >> 8) & 0xFFu) * w01 +
                                        ((c11 >> 8) & 0xFFu) * w11;
                                    float sb =
                                        (c00 & 0xFFu) * w00 +
                                        (c10 & 0xFFu) * w10 +
                                        (c01 & 0xFFu) * w01 +
                                        (c11 & 0xFFu) * w11;

                                    // Watercolor rosy cheek blush in UV space (preserves pitch-black strokes!)
                                    if (doBlush && v > 0.47f && v < 0.68f)
                                    {
                                        float bl = 0f;
                                        // Left cheek
                                        float dlx = (u - 0.215f) / 0.078f;
                                        float dly = (v - 0.560f) / 0.048f;
                                        float d2l = dlx * dlx + dly * dly;
                                        if (d2l < 1f)
                                        {
                                            float s = 1f - d2l;
                                            bl = s * s;
                                        }
                                        // Right cheek
                                        float drx = (u - 0.848f) / 0.068f;
                                        float dry = (v - 0.578f) / 0.045f;
                                        float d2r = drx * drx + dry * dry;
                                        if (d2r < 1f)
                                        {
                                            float s = 1f - d2r;
                                            float br = s * s;
                                            if (br > bl) bl = br;
                                        }
                                        if (bl > 0f)
                                        {
                                            float k = bl * blushAmount;
                                            sg *= (1f - 0.44f * k);
                                            sb *= (1f - 0.28f * k);
                                        }
                                    }

                                    // Subtle soft plump bottom-belly warm shading (tiny touch of 3D mochi roundness)
                                    if (v > 0.78f)
                                    {
                                        float rim = (v - 0.78f) / 0.22f;
                                        float shade = 1f - 0.055f * rim * rim;
                                        sr *= shade;
                                        sg *= shade;
                                        sb *= (shade * 1.005f);
                                    }

                                    if (dissolveAlphaMul < 0.999f)
                                    {
                                        sa *= dissolveAlphaMul;
                                        sr *= dissolveAlphaMul;
                                        sg *= dissolveAlphaMul;
                                        sb *= dissolveAlphaMul;
                                    }

                                    int ia = (int)(sa + 0.5f);
                                    if (ia > 255) ia = 255;
                                    int ir = (int)(sr + 0.5f);
                                    if (ir > ia) ir = ia;
                                    int ig = (int)(sg + 0.5f);
                                    if (ig > ia) ig = ia;
                                    int ib = (int)(sb + 0.5f);
                                    if (ib > ia) ib = ia;

                                    uint existing = rowPtr[px];
                                    if (existing == 0 || ia == 255)
                                    {
                                        rowPtr[px] = ((uint)ia << 24) | ((uint)ir << 16) | ((uint)ig << 8) | (uint)ib;
                                    }
                                    else
                                    {
                                        rowPtr[px] = BlendPremulOver(existing, (uint)ia, (uint)ir, (uint)ig, (uint)ib);
                                    }
                                }
                            }
                        }
                    }

                    w0 += e12_dx;
                    w1 += e20_dx;
                    w2 += e01_dx;
                }
            }
        }

        private static uint BlendPremulOver(uint dst, uint sa, uint sr, uint sg, uint sb)
        {
            uint invA = 255u - sa;
            uint da = (dst >> 24) & 0xFFu;
            uint dr = (dst >> 16) & 0xFFu;
            uint dg = (dst >> 8) & 0xFFu;
            uint db = dst & 0xFFu;

            uint oa = sa + ((da * invA + 127u) / 255u);
            uint or_ = sr + ((dr * invA + 127u) / 255u);
            uint og = sg + ((dg * invA + 127u) / 255u);
            uint ob = sb + ((db * invA + 127u) / 255u);
            if (oa > 255u) oa = 255u;
            if (or_ > oa) or_ = oa;
            if (og > oa) og = oa;
            if (ob > oa) ob = oa;
            return (oa << 24) | (or_ << 16) | (og << 8) | ob;
        }

        private static unsafe void BlendPixelStraight(uint* dst, int w, int h, int x, int y, byte r, byte g, byte b, float alpha01)
        {
            if (x < 0 || x >= w || y < 0 || y >= h || alpha01 <= 0.004f) return;
            if (alpha01 > 1f) alpha01 = 1f;
            uint sa = (uint)(alpha01 * 255f + 0.5f);
            if (sa == 0) return;
            uint sr = (r * sa + 127u) / 255u;
            uint sg = (g * sa + 127u) / 255u;
            uint sb = (b * sa + 127u) / 255u;
            int idx = y * w + x;
            uint existing = dst[idx];
            if (existing == 0)
            {
                dst[idx] = (sa << 24) | (sr << 16) | (sg << 8) | sb;
            }
            else
            {
                dst[idx] = BlendPremulOver(existing, sa, sr, sg, sb);
            }
        }

        private static unsafe void DrawSoftShadow(
            uint* dst, int w, int h, float cx, float cy, float rx, float ry, float maxAlpha,
            ref int dMinX, ref int dMinY, ref int dMaxX, ref int dMaxY)
        {
            if (rx < 2f || ry < 1f) return;
            int x0 = Math.Max(0, (int)Math.Floor(cx - rx - 1));
            int x1 = Math.Min(w - 1, (int)Math.Ceiling(cx + rx + 1));
            int y0 = Math.Max(0, (int)Math.Floor(cy - ry - 1));
            int y1 = Math.Min(h - 1, (int)Math.Ceiling(cy + ry + 1));
            if (x0 > x1 || y0 > y1) return;

            if (x0 < dMinX) dMinX = x0;
            if (y0 < dMinY) dMinY = y0;
            if (x1 > dMaxX) dMaxX = x1;
            if (y1 > dMaxY) dMaxY = y1;

            float invRx = 1f / rx;
            float invRy = 1f / ry;
            for (int y = y0; y <= y1; y++)
            {
                float dy = (y + 0.5f - cy) * invRy;
                float dy2 = dy * dy;
                if (dy2 >= 1f) continue;
                uint* row = dst + y * w;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = (x + 0.5f - cx) * invRx;
                    float r2 = dx * dx + dy2;
                    if (r2 >= 1f) continue;
                    float falloff = 1f - r2;
                    uint a = (uint)(falloff * falloff * maxAlpha + 0.5f);
                    if (a > 0)
                    {
                        // Soft cool-neutral drop shadow RGB ~ (24, 28, 40) premultiplied
                        uint sr = (24u * a) / 255u;
                        uint sg = (28u * a) / 255u;
                        uint sb = (40u * a) / 255u;
                        row[x] = (a << 24) | (sr << 16) | (sg << 8) | sb;
                    }
                }
            }
        }

        public unsafe void CopyPixelsTo(byte[] destBgra)
        {
            if (_pixelBits == IntPtr.Zero) return;
            Marshal.Copy(_pixelBits, destBgra, 0, CanvasSize * CanvasSize * 4);
        }

        private static unsafe void DrawHeart(
            uint* dst, int w, int h, float cx, float cy, float size, byte r, byte g, byte b, float alpha,
            ref int dMinX, ref int dMinY, ref int dMaxX, ref int dMaxY)
        {
            int rad = (int)Math.Ceiling(size * 1.45f);
            int x0 = Math.Max(0, (int)cx - rad);
            int x1 = Math.Min(w - 1, (int)cx + rad);
            int y0 = Math.Max(0, (int)cy - rad);
            int y1 = Math.Min(h - 1, (int)cy + rad);
            if (x0 > x1 || y0 > y1) return;

            if (x0 < dMinX) dMinX = x0;
            if (y0 < dMinY) dMinY = y0;
            if (x1 > dMaxX) dMaxX = x1;
            if (y1 > dMaxY) dMaxY = y1;

            // Exact analytical 2D Heart SDF (Inigo Quilez) for crisp, plump cartoon hearts!
            float scale = Math.Max(3f, size * 1.35f);
            float inv = 1.0f / scale;
            float aaPx = 1.35f * inv;

            for (int y = y0; y <= y1; y++)
            {
                float py = -(y + 0.5f - cy) * inv + 0.52f; // center vertically in [0..1]
                for (int x = x0; x <= x1; x++)
                {
                    float rx = (x + 0.5f - cx) * inv;
                    float px = Math.Abs(rx);
                    float sd;
                    if (py + px > 1.0f)
                    {
                        float dx = px - 0.25f;
                        float dy = py - 0.75f;
                        sd = (float)Math.Sqrt(dx * dx + dy * dy) - 0.35355339f; // sqrt(2)/4
                    }
                    else
                    {
                        float dx1 = px;
                        float dy1 = py - 1.0f;
                        float m = 0.5f * Math.Max(px + py, 0f);
                        float dx2 = px - m;
                        float dy2 = py - m;
                        float d2 = Math.Min(dx1 * dx1 + dy1 * dy1, dx2 * dx2 + dy2 * dy2);
                        sd = (float)Math.Sqrt(d2) * (px - py >= 0f ? 1f : -1f);
                    }

                    if (sd < aaPx)
                    {
                        float cov = Clamp01(0.5f - sd / aaPx);
                        if (cov > 0f)
                        {
                            // Cute glossy highlight dot on upper-left lobe
                            float hx = rx + 0.24f;
                            float hy = py - 0.76f;
                            if (hx * hx + hy * hy < 0.011f)
                            {
                                BlendPixelStraight(dst, w, h, x, y, 255, 236, 244, cov * alpha);
                            }
                            else
                            {
                                BlendPixelStraight(dst, w, h, x, y, r, g, b, cov * alpha);
                            }
                        }
                    }
                }
            }
        }

        private static unsafe void DrawSparkle(
            uint* dst, int w, int h, float cx, float cy, float size, byte r, byte g, byte b, float alpha,
            ref int dMinX, ref int dMinY, ref int dMaxX, ref int dMaxY)
        {
            int rad = (int)Math.Ceiling(size + 2f);
            int x0 = Math.Max(0, (int)cx - rad);
            int x1 = Math.Min(w - 1, (int)cx + rad);
            int y0 = Math.Max(0, (int)cy - rad);
            int y1 = Math.Min(h - 1, (int)cy + rad);
            if (x0 > x1 || y0 > y1) return;

            if (x0 < dMinX) dMinX = x0;
            if (y0 < dMinY) dMinY = y0;
            if (x1 > dMaxX) dMaxX = x1;
            if (y1 > dMaxY) dMaxY = y1;

            float inv = 1f / Math.Max(2f, size);
            for (int y = y0; y <= y1; y++)
            {
                float ay = Math.Abs(y + 0.5f - cy) * inv;
                for (int x = x0; x <= x1; x++)
                {
                    float ax = Math.Abs(x + 0.5f - cx) * inv;
                    // Astroid 4-point sparkle: sqrt(ax) + sqrt(ay) <= 1
                    float d = (float)(Math.Sqrt(ax) + Math.Sqrt(ay));
                    if (d < 1.15f)
                    {
                        float cov = Clamp01((1.05f - d) * 4.5f);
                        if (cov > 0f)
                        {
                            BlendPixelStraight(dst, w, h, x, y, r, g, b, cov * alpha);
                        }
                    }
                }
            }
        }

        private static unsafe void DrawSweatdrop(
            uint* dst, int w, int h, float cx, float cy, float size, byte r, byte g, byte b, float alpha,
            ref int dMinX, ref int dMinY, ref int dMaxX, ref int dMaxY)
        {
            int rad = (int)Math.Ceiling(size * 1.4f);
            int x0 = Math.Max(0, (int)cx - rad);
            int x1 = Math.Min(w - 1, (int)cx + rad);
            int y0 = Math.Max(0, (int)cy - rad);
            int y1 = Math.Min(h - 1, (int)cy + rad);
            if (x0 > x1 || y0 > y1) return;

            if (x0 < dMinX) dMinX = x0;
            if (y0 < dMinY) dMinY = y0;
            if (x1 > dMaxX) dMaxX = x1;
            if (y1 > dMaxY) dMaxY = y1;

            float inv = 1f / Math.Max(2f, size * 0.72f);
            for (int y = y0; y <= y1; y++)
            {
                float ny = (y + 0.5f - cy) * inv;
                for (int x = x0; x <= x1; x++)
                {
                    float nx = (x + 0.5f - cx) * inv;
                    // Teardrop width narrows smoothly toward top (-y)
                    float taper = ny < 0f ? Math.Max(0.08f, 1f + ny * 0.78f) : 1f;
                    float tx = nx / taper;
                    float d = (float)Math.Sqrt(tx * tx + (ny - 0.25f) * (ny - 0.25f) * 0.65f);
                    if (d < 1.05f && ny > -1.25f)
                    {
                        float cov = Clamp01((0.92f - d) * 5.0f);
                        if (cov > 0f)
                            BlendPixelStraight(dst, w, h, x, y, r, g, b, cov * alpha);
                    }
                }
            }
        }

        private static unsafe void DrawSleepZ(
            uint* dst, int w, int h, float cx, float cy, float size, byte r, byte g, byte b, float alpha,
            ref int dMinX, ref int dMinY, ref int dMaxX, ref int dMaxY)
        {
            float half = size * 0.55f;
            float thick = Math.Max(1.6f, size * 0.22f);
            int rad = (int)Math.Ceiling(half + thick + 2f);
            int x0 = Math.Max(0, (int)cx - rad);
            int x1 = Math.Min(w - 1, (int)cx + rad);
            int y0 = Math.Max(0, (int)cy - rad);
            int y1 = Math.Min(h - 1, (int)cy + rad);
            if (x0 > x1 || y0 > y1) return;

            if (x0 < dMinX) dMinX = x0;
            if (y0 < dMinY) dMinY = y0;
            if (x1 > dMaxX) dMaxX = x1;
            if (y1 > dMaxY) dMaxY = y1;

            for (int y = y0; y <= y1; y++)
            {
                float py = y + 0.5f - cy;
                for (int x = x0; x <= x1; x++)
                {
                    float px = x + 0.5f - cx;
                    float d1 = DistToSegment(px, py, -half, -half, half, -half);
                    float d2 = DistToSegment(px, py, half, -half, -half, half);
                    float d3 = DistToSegment(px, py, -half, half, half, half);
                    float d = Math.Min(d1, Math.Min(d2, d3));
                    if (d < thick + 1.0f)
                    {
                        float cov = Clamp01((thick - d) * 1.15f + 0.5f);
                        if (cov > 0f)
                            BlendPixelStraight(dst, w, h, x, y, r, g, b, cov * alpha);
                    }
                }
            }
        }

        private static unsafe void DrawPuff(
            uint* dst, int w, int h, float cx, float cy, float size, byte r, byte g, byte b, float alpha,
            ref int dMinX, ref int dMinY, ref int dMaxX, ref int dMaxY)
        {
            int rad = (int)Math.Ceiling(size + 2f);
            int x0 = Math.Max(0, (int)cx - rad);
            int x1 = Math.Min(w - 1, (int)cx + rad);
            int y0 = Math.Max(0, (int)cy - rad);
            int y1 = Math.Min(h - 1, (int)cy + rad);
            if (x0 > x1 || y0 > y1) return;

            if (x0 < dMinX) dMinX = x0;
            if (y0 < dMinY) dMinY = y0;
            if (x1 > dMaxX) dMaxX = x1;
            if (y1 > dMaxY) dMaxY = y1;

            float invR = 1f / Math.Max(2f, size);
            for (int y = y0; y <= y1; y++)
            {
                float dy = (y + 0.5f - cy) * invR;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = (x + 0.5f - cx) * invR;
                    float r2 = dx * dx + dy * dy;
                    if (r2 < 1f)
                    {
                        float cov = (1f - r2) * (1f - r2);
                        BlendPixelStraight(dst, w, h, x, y, r, g, b, cov * alpha);
                    }
                }
            }
        }

        private static unsafe void DrawPowderGrain(
            uint* dst, int w, int h, float cx, float cy, float size, byte r, byte g, byte b, float alpha,
            ref int dMinX, ref int dMinY, ref int dMaxX, ref int dMaxY)
        {
            float radF = Math.Max(0.9f, size * 0.55f);
            int rad = (int)Math.Ceiling(radF + 1.2f);
            int x0 = Math.Max(0, (int)cx - rad);
            int x1 = Math.Min(w - 1, (int)cx + rad);
            int y0 = Math.Max(0, (int)cy - rad);
            int y1 = Math.Min(h - 1, (int)cy + rad);
            if (x0 > x1 || y0 > y1) return;

            if (x0 < dMinX) dMinX = x0;
            if (y0 < dMinY) dMinY = y0;
            if (x1 > dMaxX) dMaxX = x1;
            if (y1 > dMaxY) dMaxY = y1;

            bool isLight = (r + g + b) > 540;
            for (int y = y0; y <= y1; y++)
            {
                float dy = y + 0.5f - cy;
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x + 0.5f - cx;
                    float d = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (d < radF + 1.0f)
                    {
                        float cov = Clamp01((radF + 0.5f - d) * 1.15f);
                        if (cov > 0f)
                        {
                            // Subtle cool outline rim on bright white grains so snow-white powder pops even on white backgrounds!
                            if (isLight && d > radF - 0.65f)
                            {
                                BlendPixelStraight(dst, w, h, x, y, 168, 176, 194, cov * alpha * 0.65f);
                            }
                            else
                            {
                                BlendPixelStraight(dst, w, h, x, y, r, g, b, cov * alpha);
                            }
                        }
                    }
                }
            }
        }

        private static float DistToSegment(float px, float py, float ax, float ay, float bx, float by)
        {
            float abx = bx - ax, aby = by - ay;
            float apx = px - ax, apy = py - ay;
            float t = (apx * abx + apy * aby) / Math.Max(1e-5f, abx * abx + aby * aby);
            if (t < 0f) t = 0f; else if (t > 1f) t = 1f;
            float dx = px - (ax + abx * t);
            float dy = py - (ay + aby * t);
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        private static float Clamp01(float v)
        {
            if (v < 0f) return 0f;
            if (v > 1f) return 1f;
            return v;
        }
    }
}
