using System;
using System.Drawing;
using System.Windows.Forms;

namespace MochiCatPet
{
    public sealed class CatWindow : Form
    {
        public Func<int, int, bool> HitTestHandler;
        public Action<int, int> PointerDownHandler;
        public Action<int, int> PointerMoveHandler;
        public Action<int, int> PointerUpHandler;
        public Action<int, int> DoubleClickHandler;
        public Action<int, int> RightClickHandler;
        public Action CaptureLostHandler;
        public bool ClickThrough;
        public bool SuspendHitTest;

        private bool _capturing;

        public CatWindow(int initialSize)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(initialSize, initialSize);
            Location = new Point(-2000, -2000);
            TopMost = true;
            DoubleBuffered = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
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
                cp.Style = Win32.WS_POPUP | Win32.WS_VISIBLE;
                cp.ExStyle = Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST | Win32.WS_EX_NOACTIVATE;
                cp.ClassStyle |= 0x0008; // CS_DBLCLKS
                return cp;
            }
        }

        public void SetAlwaysOnTop(bool topMost)
        {
            if (!IsHandleCreated) return;
            Win32.SetWindowPos(
                Handle,
                topMost ? Win32.HWND_TOPMOST : Win32.HWND_NOTOPMOST,
                0, 0, 0, 0,
                Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        }

        public void BeginPointerCapture()
        {
            if (IsHandleCreated)
            {
                _capturing = true;
                Win32.SetCapture(Handle);
            }
        }

        public void EndPointerCapture()
        {
            if (_capturing)
            {
                _capturing = false;
                Win32.ReleaseCapture();
            }
        }

        public void CommitFrame(int winX, int winY, JellyRenderer renderer)
        {
            if (!IsHandleCreated || IsDisposed) return;

            IntPtr screenDC = Win32.GetDC(IntPtr.Zero);
            try
            {
                Win32.POINT ptDst = new Win32.POINT(winX, winY);
                Win32.SIZE sz = new Win32.SIZE(renderer.CanvasSize, renderer.CanvasSize);
                Win32.POINT ptSrc = new Win32.POINT(0, 0);
                Win32.BLENDFUNCTION blend = new Win32.BLENDFUNCTION();
                blend.BlendOp = Win32.AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = Win32.AC_SRC_ALPHA;

                Win32.UpdateLayeredWindow(
                    Handle,
                    screenDC,
                    ref ptDst,
                    ref sz,
                    renderer.MemDC,
                    ref ptSrc,
                    0,
                    ref blend,
                    Win32.ULW_ALPHA);
            }
            finally
            {
                Win32.ReleaseDC(IntPtr.Zero, screenDC);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Layered window pixels are committed directly via UpdateLayeredWindow
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Layered window pixels are committed directly via UpdateLayeredWindow
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Win32.WM_MOUSEACTIVATE:
                    m.Result = new IntPtr(Win32.MA_NOACTIVATE);
                    return;

                case Win32.WM_NCHITTEST:
                    if ((ClickThrough || SuspendHitTest) && !_capturing)
                    {
                        m.Result = new IntPtr(Win32.HTTRANSPARENT);
                        return;
                    }
                    if (_capturing)
                    {
                        m.Result = new IntPtr(Win32.HTCLIENT);
                        return;
                    }
                    int sx = (short)(m.LParam.ToInt64() & 0xFFFF);
                    int sy = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF);
                    if (HitTestHandler != null && HitTestHandler(sx, sy))
                    {
                        m.Result = new IntPtr(Win32.HTCLIENT);
                    }
                    else
                    {
                        m.Result = new IntPtr(Win32.HTTRANSPARENT);
                    }
                    return;

                case Win32.WM_LBUTTONDOWN:
                    {
                        Win32.POINT pt;
                        Win32.GetCursorPos(out pt);
                        if (PointerDownHandler != null) PointerDownHandler(pt.X, pt.Y);
                        return;
                    }

                case Win32.WM_LBUTTONDBLCLK:
                    {
                        Win32.POINT pt;
                        Win32.GetCursorPos(out pt);
                        if (DoubleClickHandler != null) DoubleClickHandler(pt.X, pt.Y);
                        return;
                    }

                case Win32.WM_MOUSEMOVE:
                    if (_capturing)
                    {
                        Win32.POINT pt;
                        Win32.GetCursorPos(out pt);
                        if (PointerMoveHandler != null) PointerMoveHandler(pt.X, pt.Y);
                    }
                    return;

                case Win32.WM_LBUTTONUP:
                    if (_capturing)
                    {
                        Win32.POINT pt;
                        Win32.GetCursorPos(out pt);
                        EndPointerCapture();
                        if (PointerUpHandler != null) PointerUpHandler(pt.X, pt.Y);
                    }
                    return;

                case Win32.WM_RBUTTONDOWN:
                    return;

                case Win32.WM_RBUTTONUP:
                    {
                        Win32.POINT pt;
                        Win32.GetCursorPos(out pt);
                        if (RightClickHandler != null) RightClickHandler(pt.X, pt.Y);
                        return;
                    }

                case Win32.WM_CAPTURECHANGED:
                    if (_capturing)
                    {
                        _capturing = false;
                        if (CaptureLostHandler != null) CaptureLostHandler();
                    }
                    break;
            }

            base.WndProc(ref m);
        }
    }
}
