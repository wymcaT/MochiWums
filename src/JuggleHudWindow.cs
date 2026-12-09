using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MochiCatPet
{
    public enum JuggleHudMode
    {
        Hidden = 0,
        Running = 1,
        Failed = 2,
        NewRecord = 3
    }

    public sealed class JuggleHudWindow : Form
    {
        private readonly int _hudW;
        private readonly int _hudH;
        private readonly float _dpiScale;

        private bool _isShown;
        private float _opacity01;
        private string _lastRenderKey = "";

        public JuggleHudWindow(float dpiScale)
        {
            _dpiScale = Math.Max(1.0f, Math.Min(2.25f, dpiScale));
            _hudW = (int)Math.Round(286f * _dpiScale);
            _hudH = (int)Math.Round(116f * _dpiScale);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(_hudW, _hudH);
            Location = new Point(-32000, -32000);
            TopMost = true;
            DoubleBuffered = false;
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style = Win32.WS_POPUP;
                // 100% click-through floating HUD: never blocks grabbing wums near top-right!
                cp.ExStyle = Win32.WS_EX_LAYERED | Win32.WS_EX_TRANSPARENT | Win32.WS_EX_TOOLWINDOW |
                             Win32.WS_EX_TOPMOST | Win32.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        public void UpdateHud(
            JuggleHudMode mode,
            double elapsedSec,
            double bestSec,
            int wumCount,
            bool isBeatingRecord,
            float targetAlpha,
            Rectangle workArea)
        {
            if (mode == JuggleHudMode.Hidden && targetAlpha <= 0.01f)
            {
                if (_isShown)
                {
                    _isShown = false;
                    _opacity01 = 0f;
                    _lastRenderKey = "";
                    Hide();
                }
                return;
            }

            if (!_isShown)
            {
                Show();
                Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0,
                    Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
                _isShown = true;
            }

            _opacity01 = Math.Max(0f, Math.Min(1f, targetAlpha));
            int alphaByte = (int)Math.Round(_opacity01 * 255f);
            if (alphaByte < 2) return;

            // Avoid redundant GDI+ redraws if visual content & opacity didn't change
            string key = string.Format("{0}|{1:F2}|{2:F2}|{3}|{4}|{5}",
                (int)mode, elapsedSec, bestSec, wumCount, isBeatingRecord ? 1 : 0, alphaByte);
            if (key == _lastRenderKey) return;
            _lastRenderKey = key;

            int margin = (int)Math.Round(22f * _dpiScale);
            int slideOffset = (int)Math.Round((1f - _opacity01) * 18f * _dpiScale);
            int winX = workArea.Right - _hudW - margin;
            int winY = workArea.Top + margin - slideOffset;

            using (Bitmap bmp = RenderCardBitmap(_hudW, _hudH, _dpiScale, mode, elapsedSec, bestSec, wumCount, isBeatingRecord))
            {
                CommitBitmap(bmp, winX, winY, (byte)alphaByte);
            }
        }

        public static Bitmap RenderCardBitmap(
            int w,
            int h,
            float dpiScale,
            JuggleHudMode mode,
            double elapsedSec,
            double bestSec,
            int wumCount,
            bool isBeatingRecord)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                float pad = 4f * dpiScale;
                float radius = 16f * dpiScale;
                RectangleF card = new RectangleF(pad, pad, w - pad * 2f, h - pad * 2f);

                // Theme palette based on live state
                Color bgTop, bgBot, borderCol, accentCol, titleCol;
                string titleText;
                if (mode == JuggleHudMode.NewRecord)
                {
                    bgTop = Color.FromArgb(236, 44, 34, 18);
                    bgBot = Color.FromArgb(238, 28, 22, 14);
                    borderCol = Color.FromArgb(245, 255, 210, 88);
                    accentCol = Color.FromArgb(255, 255, 222, 102);
                    titleCol = Color.FromArgb(255, 255, 226, 128);
                    titleText = string.Format("★ 刷新浮空最佳！（{0}只）", wumCount);
                }
                else if (mode == JuggleHudMode.Failed)
                {
                    bgTop = Color.FromArgb(232, 46, 22, 28);
                    bgBot = Color.FromArgb(236, 30, 16, 22);
                    borderCol = Color.FromArgb(235, 255, 118, 134);
                    accentCol = Color.FromArgb(255, 255, 148, 158);
                    titleCol = Color.FromArgb(255, 255, 178, 186);
                    titleText = string.Format("× wum 落地失败！（{0}只）", wumCount);
                }
                else if (isBeatingRecord)
                {
                    bgTop = Color.FromArgb(232, 34, 32, 22);
                    bgBot = Color.FromArgb(236, 22, 22, 18);
                    borderCol = Color.FromArgb(245, 255, 212, 92);
                    accentCol = Color.FromArgb(255, 255, 222, 108);
                    titleCol = Color.FromArgb(255, 255, 228, 134);
                    titleText = string.Format("★ 正在破纪录！（{0}只浮空）", wumCount);
                }
                else
                {
                    bgTop = Color.FromArgb(228, 26, 31, 44);
                    bgBot = Color.FromArgb(234, 18, 22, 33);
                    borderCol = Color.FromArgb(210, 126, 198, 255);
                    accentCol = Color.FromArgb(255, 245, 249, 255);
                    titleCol = Color.FromArgb(255, 152, 214, 255);
                    titleText = string.Format("✦ 浮空挑战中（{0}只）", wumCount);
                }

                // Soft drop shadow
                using (GraphicsPath shadowPath = RoundedRect(new RectangleF(card.X + 1f * dpiScale, card.Y + 3f * dpiScale, card.Width, card.Height), radius))
                using (SolidBrush shadowBrush = new SolidBrush(Color.FromArgb(72, 0, 0, 0)))
                {
                    g.FillPath(shadowBrush, shadowPath);
                }

                // Frosted dark glass card
                using (GraphicsPath path = RoundedRect(card, radius))
                using (LinearGradientBrush bgBrush = new LinearGradientBrush(card, bgTop, bgBot, 90f))
                using (Pen borderPen = new Pen(borderCol, 1.8f * dpiScale))
                {
                    g.FillPath(bgBrush, path);
                    g.DrawPath(borderPen, path);
                }

                float leftX = card.X + 16f * dpiScale;
                using (Font titleFont = new Font("Microsoft YaHei UI", 13.5f * dpiScale, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font timeFont = new Font("Consolas", 35f * dpiScale, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font subFont = new Font("Microsoft YaHei UI", 12.2f * dpiScale, FontStyle.Regular, GraphicsUnit.Pixel))
                using (SolidBrush titleBrush = new SolidBrush(titleCol))
                using (SolidBrush timeBrush = new SolidBrush(accentCol))
                using (SolidBrush subBrush = new SolidBrush(Color.FromArgb(225, 206, 214, 232)))
                {
                    // Header row
                    g.DrawString(titleText, titleFont, titleBrush, leftX, card.Y + 11f * dpiScale);

                    // Big live timer
                    string timeStr = string.Format("{0:00.00} s", Math.Max(0.0, elapsedSec));
                    g.DrawString(timeStr, timeFont, timeBrush, leftX - 2f * dpiScale, card.Y + 34f * dpiScale);

                    // Best record footer
                    string subText;
                    if (bestSec > 0.001)
                    {
                        subText = string.Format("★ 历史最佳：{0:F2} 秒", bestSec);
                    }
                    else
                    {
                        subText = "★ 冲刺你的首个浮空纪录！";
                    }
                    g.DrawString(subText, subFont, subBrush, leftX, card.Bottom - 26f * dpiScale);
                }
            }
            return bmp;
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            GraphicsPath path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void CommitBitmap(Bitmap bmp, int winX, int winY, byte alphaByte)
        {
            if (!IsHandleCreated || IsDisposed) return;

            IntPtr screenDC = Win32.GetDC(IntPtr.Zero);
            IntPtr memDC = Win32.CreateCompatibleDC(screenDC);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = Win32.SelectObject(memDC, hBitmap);

                Win32.POINT ptDst = new Win32.POINT(winX, winY);
                Win32.SIZE sz = new Win32.SIZE(bmp.Width, bmp.Height);
                Win32.POINT ptSrc = new Win32.POINT(0, 0);
                Win32.BLENDFUNCTION blend = new Win32.BLENDFUNCTION();
                blend.BlendOp = Win32.AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = alphaByte;
                blend.AlphaFormat = Win32.AC_SRC_ALPHA;

                Win32.UpdateLayeredWindow(
                    Handle,
                    screenDC,
                    ref ptDst,
                    ref sz,
                    memDC,
                    ref ptSrc,
                    0,
                    ref blend,
                    Win32.ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero) Win32.SelectObject(memDC, oldBitmap);
                if (hBitmap != IntPtr.Zero) Win32.DeleteObject(hBitmap);
                Win32.DeleteDC(memDC);
                Win32.ReleaseDC(IntPtr.Zero, screenDC);
            }
        }
    }
}
