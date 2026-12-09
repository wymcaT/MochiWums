using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;

namespace MochiCatPet
{
    public sealed class WindowLedgeTracker
    {
        public readonly List<LedgeSegment> Ledges = new List<LedgeSegment>(32);

        private readonly uint _ownPid;
        private readonly StringBuilder _clsBuf = new StringBuilder(128);
        private readonly List<Win32.RECT> _occluders = new List<Win32.RECT>(64);

        public WindowLedgeTracker()
        {
            _ownPid = (uint)Process.GetCurrentProcess().Id;
        }

        public void Refresh(Rectangle[] workAreas)
        {
            Ledges.Clear();
            _occluders.Clear();
            if (workAreas == null || workAreas.Length == 0) return;

            Win32.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (!Win32.IsWindowVisible(hwnd) || Win32.IsIconic(hwnd))
                    return true;

                uint pid;
                Win32.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == _ownPid)
                    return true;

                int exStyle = Win32.GetWindowLong(hwnd, Win32.GWL_EXSTYLE);
                if ((exStyle & Win32.WS_EX_TOOLWINDOW) != 0)
                    return true;
                if ((exStyle & Win32.WS_EX_TRANSPARENT) != 0 && (exStyle & Win32.WS_EX_LAYERED) != 0)
                    return true;

                // Ignore cloaked UWP / virtual-desktop-hidden windows
                int cloaked = 0;
                if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
                    return true;

                _clsBuf.Length = 0;
                Win32.GetClassName(hwnd, _clsBuf, _clsBuf.Capacity);
                string cls = _clsBuf.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                    cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow")
                {
                    return true;
                }

                Win32.RECT r;
                if (Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out r, 16) != 0)
                {
                    if (!Win32.GetWindowRect(hwnd, out r))
                        return true;
                }

                int w = r.Width;
                int h = r.Height;
                if (w < 160 || h < 80)
                    return true;

                // Check against every connected monitor's work area so windows on secondary monitors also act as ledges!
                for (int m = 0; m < workAreas.Length; m++)
                {
                    Rectangle wa = workAreas[m];
                    if (r.Top >= wa.Top + 48 && r.Top <= wa.Bottom - 60 &&
                        r.Right > wa.Left + 80 && r.Left < wa.Right - 80)
                    {
                        int segL = Math.Max(wa.Left, r.Left);
                        int segR = Math.Min(wa.Right, r.Right);
                        AddVisibleIntervals(segL, segR, r.Top, hwnd);
                    }
                }

                _occluders.Add(r);
                return _occluders.Count < 48;
            }, IntPtr.Zero);
        }

        private void AddVisibleIntervals(int left, int right, int topY, IntPtr hwnd)
        {
            // Subtract any higher Z-order windows that cover this top edge
            List<int> starts = new List<int>(4);
            List<int> ends = new List<int>(4);
            starts.Add(left);
            ends.Add(right);

            for (int i = 0; i < _occluders.Count && starts.Count > 0; i++)
            {
                Win32.RECT occ = _occluders[i];
                if (topY < occ.Top - 2 || topY > occ.Bottom + 2) continue;
                for (int s = starts.Count - 1; s >= 0; s--)
                {
                    int a = starts[s];
                    int b = ends[s];
                    if (occ.Right <= a || occ.Left >= b) continue;
                    starts.RemoveAt(s);
                    ends.RemoveAt(s);
                    if (occ.Left > a)
                    {
                        starts.Add(a);
                        ends.Add(occ.Left);
                    }
                    if (occ.Right < b)
                    {
                        starts.Add(occ.Right);
                        ends.Add(b);
                    }
                }
            }

            for (int i = 0; i < starts.Count; i++)
            {
                if (ends[i] - starts[i] >= 90)
                {
                    LedgeSegment seg = new LedgeSegment();
                    seg.Left = starts[i];
                    seg.Right = ends[i];
                    seg.Top = topY;
                    seg.Hwnd = hwnd;
                    Ledges.Add(seg);
                }
            }
        }
    }
}
