using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace PersonalHub.Core.Platform {
    internal sealed class CapturedCursor : IDisposable {
        private IntPtr _hIcon;
        public Point DrawLocation { get; private set; } // 相对 virtualScreen 左上角

        public CapturedCursor(IntPtr hIcon, Point drawLocation) {
            _hIcon = hIcon;
            DrawLocation = drawLocation;
        }

        public void DrawOnto(Graphics g, Point originOffset) {
            if (_hIcon == IntPtr.Zero) return;
            IntPtr hdc = g.GetHdc();
            try {
                Native.DrawIconEx(
                    hdc,
                    DrawLocation.X + originOffset.X,
                    DrawLocation.Y + originOffset.Y,
                    _hIcon,
                    0,
                    0,
                    0,
                    IntPtr.Zero,
                    Native.DI_NORMAL
                );
            } finally {
                g.ReleaseHdc(hdc);
            }
        }

        public void Dispose() {
            if (_hIcon != IntPtr.Zero) {
                Native.DestroyIcon(_hIcon);
                _hIcon = IntPtr.Zero;
            }
        }

        private static class Native {
            public const int CURSOR_SHOWING = 0x00000001;
            public const int DI_NORMAL = 0x0003;

            [StructLayout(LayoutKind.Sequential)]
            public struct POINT {
                public int X;
                public int Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct CURSORINFO {
                public int cbSize;
                public int flags;
                public IntPtr hCursor;
                public POINT ptScreenPos;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct ICONINFO {
                public bool fIcon;
                public int xHotspot;
                public int yHotspot;
                public IntPtr hbmMask;
                public IntPtr hbmColor;
            }

            [DllImport("user32.dll")]
            public static extern bool GetCursorInfo(ref CURSORINFO pci);

            [DllImport("user32.dll")]
            public static extern IntPtr CopyIcon(IntPtr hIcon);

            [DllImport("user32.dll")]
            public static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

            [DllImport("user32.dll")]
            public static extern bool DrawIconEx(
                IntPtr hdc,
                int xLeft,
                int yTop,
                IntPtr hIcon,
                int cxWidth,
                int cyWidth,
                uint istepIfAniCur,
                IntPtr hbrFlickerFreeDraw,
                int diFlags
            );

            [DllImport("user32.dll")]
            public static extern bool DestroyIcon(IntPtr hIcon);

            [DllImport("gdi32.dll")]
            public static extern bool DeleteObject(IntPtr hObject);
        }

        public static CapturedCursor Capture(Rectangle virtualScreen) {
            try {
                var ci = new Native.CURSORINFO();
                ci.cbSize = Marshal.SizeOf(typeof(Native.CURSORINFO));
                if (!Native.GetCursorInfo(ref ci)) return null;
                if ((ci.flags & Native.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return null;

                IntPtr copy = Native.CopyIcon(ci.hCursor);
                if (copy == IntPtr.Zero) return null;

                Native.ICONINFO ii;
                if (!Native.GetIconInfo(copy, out ii)) {
                    Native.DestroyIcon(copy);
                    return null;
                }
                if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);

                var loc = new Point(
                    ci.ptScreenPos.X - ii.xHotspot - virtualScreen.X,
                    ci.ptScreenPos.Y - ii.yHotspot - virtualScreen.Y
                );
                return new CapturedCursor(copy, loc);
            } catch {
                return null;
            }
        }
    }
}
