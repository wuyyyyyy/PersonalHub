using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace PersonalHub.Modules.Screenshot {
    internal static class WindowDetector {
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_CLOAKED = 14;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        public static List<Rectangle> CaptureWindowBounds(Rectangle virtualScreen, IntPtr excludeHwnd) {
            var rects = new List<Rectangle>();
            IntPtr shellHwnd = GetShellWindow();

            EnumWindows((hWnd, lParam) => {
                if (hWnd == IntPtr.Zero || hWnd == shellHwnd || hWnd == excludeHwnd) return true;
                if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;

                int cloaked = 0;
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, Marshal.SizeOf(typeof(int))) == 0 && cloaked != 0) {
                    return true;
                }

                int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0) {
                    return true;
                }

                RECT r;
                if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) != 0) {
                    if (!GetWindowRect(hWnd, out r)) return true;
                }

                var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                rect.Intersect(virtualScreen);
                if (rect.Width >= 24 && rect.Height >= 24) {
                    rects.Add(rect);
                }
                return true;
            }, IntPtr.Zero);

            return rects;
        }

        public static Rectangle HitTest(List<Rectangle> rects, Point screenPt, Rectangle fallback) {
            if (rects != null) {
                for (int i = 0; i < rects.Count; i++) {
                    if (rects[i].Contains(screenPt)) {
                        return rects[i];
                    }
                }
            }
            return fallback;
        }
    }
}
