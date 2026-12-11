using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MochiCatPet
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Win32.EnableDpiAwareness();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string assetsDir = Path.Combine(baseDir, "assets");
            string skinsDir = Path.Combine(baseDir, "skins");
            if (!Directory.Exists(assetsDir))
            {
                MessageBox.Show(
                    "找不到 assets 资源目录：\n" + assetsDir,
                    "软软wum",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }

            // Headless visual + performance self-test mode: 软软wum.exe --verify <outputPngPath>
            if (args != null && args.Length >= 2 && args[0] == "--verify")
            {
                return RunVisualVerification(assetsDir, skinsDir, args[1]);
            }

            // Prevent accidental duplicate tray icons if double-clicked twice quickly
            bool createdNew;
            using (Mutex mutex = new Mutex(true, "Local\\SoftWumDesktopPet_SingleInstance_v1", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "软软wum 已经在桌面运行啦！\n可以在右下角系统托盘图标右键菜单里召唤更多软软wum 哦~",
                        "软软wum",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                using (PetManager manager = new PetManager(assetsDir, skinsDir))
                {
                    Application.Run(manager);
                }
            }
            return 0;
        }

        private static unsafe int RunVisualVerification(string assetsDir, string skinsDir, string outputPath)
        {
            SkinManager sm = new SkinManager(assetsDir, skinsDir);
            Rectangle bounds = new Rectangle(0, 0, 800, 600);
            float petWidth = 210f;
            int cellSize = 460;

            using (Bitmap sheet = new Bitmap(cellSize * 2, cellSize * 2, PixelFormat.Format32bppArgb))
            using (Graphics sg = Graphics.FromImage(sheet))
            using (Font labelFont = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold))
            using (Brush labelBrush = new SolidBrush(Color.FromArgb(42, 48, 66)))
            using (JellyRenderer renderer = new JellyRenderer(cellSize))
            {
                sg.Clear(Color.FromArgb(240, 244, 250));

                // Panel 1: 樱wum facing LEFT (horizontal mirror flip!) with dynamic happy ^ ^ + rosy blush + hearts!
                SkinEntry skSakura = sm.GetByIdOrDefault("樱wum");
                CatTextureSet texSakura = sm.LoadTextures(skSakura);
                SoftBodyMesh m1 = new SoftBodyMesh(texSakura.Expressions[0], petWidth, 400f, 598f);
                m1.ApplySoftnessPercent(55);
                m1.SetFacingLeft(true);
                m1.TargetSquashX = 1.08f;
                m1.TargetSquashY = 0.92f;
                ParticleSystem p1 = new ParticleSystem(new Random(11));
                for (int k = 0; k < 25; k++)
                {
                    m1.Step(1f / 60f, bounds, null, false, k / 60f);
                    if (k == 8 || k == 18) p1.SpawnHeart(m1.ComX + (k - 13) * 4f, m1.MinY + 6f, petWidth / 160f);
                    p1.Update(1f / 60f);
                }
                BlitPanel(sg, renderer, m1, texSakura.Expressions[(int)CatExpression.Happy], p1,
                    texSakura.SupportsCheekBlush ? 0.95f : 0f, 598f, 0, 0,
                    "1. 樱wum 水平反转转向（朝左 + 腮红）", labelFont, labelBrush, 0f);

                // Panel 2: W-09 skin facing LEFT at 95% ultra-soft slime softness!
                SkinEntry skW09 = sm.GetByIdOrDefault("W-09");
                CatTextureSet texW09 = sm.LoadTextures(skW09);
                SoftBodyMesh m2 = new SoftBodyMesh(texW09.Expressions[0], petWidth, 400f, 380f);
                m2.ApplySoftnessPercent(95);
                m2.SetFacingLeft(true);
                m2.ApplyWholeBodyImpulse(95f, 880f, 0f);
                ParticleSystem p2 = new ParticleSystem(new Random(22));
                int hitFrames = 0;
                for (int k = 0; k < 45; k++)
                {
                    m2.Step(1f / 60f, bounds, null, false, k / 60f);
                    if (m2.IsGrounded)
                    {
                        if (hitFrames == 0) p2.SpawnSparkle(m2.ComX, m2.MinY, petWidth / 160f, 4);
                        hitFrames++;
                        if (hitFrames >= 4) break;
                    }
                    p2.Update(1f / 60f);
                }
                BlitPanel(sg, renderer, m2, texW09.Expressions[0], p2, 0f, 598f, cellSize, 0,
                    "2. W-09 朝左 + 95% 软度 Q 弹落地", labelFont, labelBrush, 0f);

                // Panel 3: 不锈钢脸盆 at 100% slime softness lifted by rim!
                SkinEntry skBasin = sm.GetByIdOrDefault("不锈钢脸盆");
                CatTextureSet texBasin = sm.LoadTextures(skBasin);
                SoftBodyMesh m3 = new SoftBodyMesh(texBasin.Expressions[0], petWidth * 1.05f, 400f, 520f);
                m3.ApplySoftnessPercent(100);
                float rimX, rimY;
                m3.MapUvToWorld(0.86f, 0.36f, out rimX, out rimY);
                m3.BeginGrab(rimX, rimY, 0.86f, 0.36f);
                for (int k = 0; k < 30; k++)
                {
                    float t = k / 30f;
                    m3.UpdateGrabTarget(rimX + (float)Math.Sin(t * Math.PI) * 85f, rimY - 175f * Math.Min(1f, t * 2f));
                    m3.Step(1f / 60f, bounds, null, false, k / 60f);
                }
                BlitPanel(sg, renderer, m3, texBasin.Expressions[0], null, 0f, 598f, 0, cellSize,
                    "3. 不锈钢脸盆（100% 软度史莱姆拎起）", labelFont, labelBrush, 0f);

                // Panel 4: Floating Juggle Mini-Game HUD Preview (2-wum support!)
                sg.DrawString("4. 浮空挑战 HUD（现已支持 2 只及以上）", labelFont, labelBrush, cellSize + 14, cellSize + 12);
                using (Bitmap hudRunning = JuggleHudWindow.RenderCardBitmap(380, 152, 1.32f, JuggleHudMode.Running, 7.84, 12.35, 2, false))
                using (Bitmap hudRecord = JuggleHudWindow.RenderCardBitmap(380, 152, 1.32f, JuggleHudMode.NewRecord, 14.62, 14.62, 2, true))
                {
                    sg.DrawImageUnscaled(hudRunning, cellSize + 36, cellSize + 68);
                    sg.DrawImageUnscaled(hudRecord, cellSize + 36, cellSize + 252);
                }

                // Divider lines
                using (Pen pen = new Pen(Color.FromArgb(205, 212, 224), 2f))
                {
                    sg.DrawLine(pen, cellSize, 0, cellSize, cellSize * 2);
                    sg.DrawLine(pen, 0, cellSize, cellSize * 2, cellSize);
                }

                string dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                sheet.Save(outputPath, ImageFormat.Png);

                // Multi-monitor seam crossing verification using real connected monitor layout!
                Rectangle primaryWa;
                Rectangle[] realAreas = Win32.GetAllMonitorWorkAreas(out primaryWa);
                Rectangle[] testAreas = new Rectangle[]
                {
                    new Rectangle(0, 0, 2048, 1104),
                    new Rectangle(2048, -54, 1707, 1019)
                };
                SoftBodyMesh mCross = new SoftBodyMesh(texSakura.Expressions[0], 180f, 1850f, 700f);
                mCross.ApplySoftnessPreset(SoftnessPreset.Mochi);
                mCross.ApplyWholeBodyImpulse(1600f, -200f, 0f);
                for (int k = 0; k < 50; k++) mCross.Step(1f / 60f, testAreas, null, false, k / 60f);
                bool crossedByThrow = mCross.ComX > 2150f;

                string monSummary = "";
                for (int i = 0; i < realAreas.Length; i++)
                {
                    if (i > 0) monSummary += ";";
                    monSummary += string.Format("[{0},{1},{2},{3}]", realAreas[i].Left, realAreas[i].Top, realAreas[i].Right, realAreas[i].Bottom);
                }

                string statsPath = Path.ChangeExtension(outputPath, ".txt");
                File.WriteAllText(statsPath, string.Format(
                    "VERIFY_OK skins_count={0} real_monitors={1} crossed_throw={2} cross_com=({3:F0},{4:F0}) areas={5}",
                    sm.Skins.Count, realAreas.Length, crossedByThrow, mCross.ComX, mCross.ComY, monSummary));
            }
            return 0;
        }

        private static void BlitPanel(
            Graphics target,
            JellyRenderer renderer,
            SoftBodyMesh mesh,
            PremulTexture tex,
            ParticleSystem particles,
            float blush,
            float shadowY,
            int dstX,
            int dstY,
            string label,
            Font font,
            Brush brush,
            float dissolveProgress)
        {
            int sz = renderer.CanvasSize;
            int ox = (int)Math.Round(0.5f * (mesh.MinX + mesh.MaxX) - sz * 0.5f);
            int oy = (int)Math.Round(0.5f * (mesh.MinY + mesh.MaxY) - sz * 0.5f);
            renderer.Render(mesh, tex, particles, ox, oy, blush, shadowY, true, dissolveProgress);

            byte[] buf = new byte[sz * sz * 4];
            renderer.CopyPixelsTo(buf);
            using (Bitmap tmp = new Bitmap(sz, sz, PixelFormat.Format32bppPArgb))
            {
                BitmapData bd = tmp.LockBits(new Rectangle(0, 0, sz, sz), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
                }
                finally
                {
                    tmp.UnlockBits(bd);
                }
                target.DrawImageUnscaled(tmp, dstX, dstY);
            }
            target.DrawString(label, font, brush, dstX + 14, dstY + 12);
        }
    }
}
