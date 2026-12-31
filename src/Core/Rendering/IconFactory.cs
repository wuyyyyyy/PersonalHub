using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PersonalHub.Core.Rendering {
    internal enum TrayNoticeState {
        None,
        Done,
        Error
    }

    internal static class IconFactory {
        public static readonly Color NormalUserColor = Color.FromArgb(110, 125, 145); // #6E7D91 灰
        public static readonly Color NormalAdminColor = Color.FromArgb(34, 197, 94);  // #22C55E 绿
        public static readonly Color AlertDotColor = Color.FromArgb(239, 68, 68);     // #EF4444 红（错误）
        public static readonly Color DoneDotColor = Color.FromArgb(59, 130, 246);     // #3B82F6 蓝（完成）

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        public static Icon CreateTrayIcon(bool isAdmin, bool hasAlert) {
            return CreateTrayIcon(isAdmin, hasAlert ? TrayNoticeState.Error : TrayNoticeState.None);
        }

        public static Icon CreateTrayIcon(bool isAdmin, TrayNoticeState noticeState) {
            // 至少以 32x32 绘制，避免未开启 DPI 感知时按 16x16 绘制再被系统放大发虚
            int size = SystemInformation.SmallIconSize.Width;
            if (size < 32) size = 32;
            if (size > 64) size = 64;

            Color privColor = isAdmin ? NormalAdminColor : NormalUserColor;
            if (noticeState == TrayNoticeState.Error) {
                return CreateRingIcon(size, privColor, AlertDotColor, true);
            }
            if (noticeState == TrayNoticeState.Done) {
                return CreateRingIcon(size, privColor, DoneDotColor, true);
            }
            return CreateRingIcon(size, privColor, Color.White, false);
        }

        public static Icon CreateWindowIcon() {
            try {
                Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exeIcon != null) {
                    return exeIcon;
                }
            } catch {
                // 回退到自绘绿色圆环图标
            }
            return CreateRingIcon(32, NormalAdminColor, Color.White, false);
        }

        public static Icon CreateRingIcon(int size, Color outerColor, Color innerColor, bool isAlert) {
            using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp)) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Transparent);

                float pad = size * 0.0625f;
                float outerD = size - 2f * pad;
                using (var outerBrush = new SolidBrush(outerColor)) {
                    g.FillEllipse(outerBrush, pad, pad, outerD, outerD);
                }

                // 告警图标保留当前权限外圈（绿/灰），仅将中心圆点改为红色，中间不加白色隔离圈
                float innerD = isAlert ? (size * 0.44f) : (size * 0.34f);
                float innerXY = (size - innerD) / 2f;
                using (var innerBrush = new SolidBrush(innerColor)) {
                    g.FillEllipse(innerBrush, innerXY, innerXY, innerD, innerD);
                }

                IntPtr hIcon = bmp.GetHicon();
                try {
                    return (Icon)Icon.FromHandle(hIcon).Clone();
                } finally {
                    DestroyIcon(hIcon);
                }
            }
        }
    }
}
