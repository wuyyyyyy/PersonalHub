using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;

namespace PersonalHub.Modules.Screenshot {
    internal sealed class PinWindow : Form {
        public const int GlowMargin = 8;

        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WM_GETMINMAXINFO = 0x0024;
        private const int WM_WINDOWPOSCHANGING = 0x0046;
        private const int WM_NCHITTEST = 0x0084;
        private const int HTTRANSPARENT = -1;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;
        private const int ULW_ALPHA = 0x00000002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE {
            public int cx;
            public int cy;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(
            IntPtr hwnd,
            IntPtr hdcDst,
            ref POINT pptDst,
            ref SIZE psize,
            IntPtr hdcSrc,
            ref POINT pptSrc,
            int crKey,
            ref BLENDFUNCTION pblend,
            int dwFlags
        );

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int X,
            int Y,
            int cx,
            int cy,
            uint uFlags
        );

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        private readonly Bitmap _sourceImage;
        private readonly ImageAttributes _wrapAttributes;
        private readonly HotkeyManager _hotkeys;
        private readonly Action<Bitmap> _onOcrRequested;
        private readonly Action _onCloseAllRequested;
        private readonly Func<PinZoomAnchor> _getZoomAnchor;
        private readonly Action<PinZoomAnchor> _setZoomAnchor;

        private readonly ToolStripMenuItem _topMostItem;
        private readonly ToolStripMenuItem _showBorderItem;
        private readonly ToolStripMenuItem _zoomCursorItem;
        private readonly ToolStripMenuItem _zoomTopLeftItem;
        private readonly ToolStripMenuItem _copyMenuItem;
        private readonly ToolStripMenuItem _saveMenuItem;
        private readonly System.Windows.Forms.Timer _osdTimer;
        private readonly float _initialFitScale;

        private float _scale;
        private double _pinOpacity = 1.0;
        private double _imgLeftD;
        private double _imgTopD;
        private int _imgLeft;
        private int _imgTop;
        private int _imgW;
        private int _imgH;
        private int _desiredW;
        private int _desiredH;
        private bool _isActive = true;
        private bool _showBorder = true;
        private bool _disposing;
        private bool _dragging;
        private bool _movedDuringDrag;
        private Point _dragStartCursor;
        private int _dragStartImgLeft;
        private int _dragStartImgTop;
        private string _osdText;

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle = (cp.ExStyle | WS_EX_LAYERED | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
                return cp;
            }
        }

        public Rectangle ImageScreenBounds {
            get { return new Rectangle(_imgLeft, _imgTop, _imgW, _imgH); }
        }

        public float CurrentScale {
            get { return _scale; }
        }

        public bool IsActiveGlow {
            get { return _isActive; }
        }

        public bool ShowBorder {
            get { return _showBorder; }
            set {
                if (_showBorder == value) return;
                _showBorder = value;
                if (_showBorderItem != null) {
                    _showBorderItem.Checked = _showBorder;
                }
                RenderLayered();
            }
        }

        public PinWindow(
            Bitmap image,
            Point location,
            Icon windowIcon,
            HotkeyManager hotkeyManager,
            Func<PinZoomAnchor> getZoomAnchor,
            Action<PinZoomAnchor> setZoomAnchor,
            Action<Bitmap> onOcrRequested,
            Action onCloseAllRequested
        ) {
            _sourceImage = CreateOpaquePArgbClone(image);
            _wrapAttributes = new ImageAttributes();
            // HighQualityBicubic 采样边界外像素时使用镜像边界，消除放大 >100% 时边缘透白
            _wrapAttributes.SetWrapMode(WrapMode.TileFlipXY);

            _hotkeys = hotkeyManager;
            _getZoomAnchor = getZoomAnchor;
            _setZoomAnchor = setZoomAnchor;
            _onOcrRequested = onOcrRequested;
            _onCloseAllRequested = onCloseAllRequested;

            Rectangle workArea = Screen.FromPoint(location).WorkingArea;
            float maxW = Math.Max(100, workArea.Width * 0.90f);
            float maxH = Math.Max(100, workArea.Height * 0.90f);
            float fit = Math.Min(1.0f, Math.Min(maxW / _sourceImage.Width, maxH / _sourceImage.Height));
            if (fit <= 0.05f) fit = 0.05f;
            _initialFitScale = fit;
            _scale = fit;

            _imgW = Math.Max(1, (int)Math.Round(_sourceImage.Width * _scale));
            _imgH = Math.Max(1, (int)Math.Round(_sourceImage.Height * _scale));

            Point initLoc = location;
            if (_scale < 0.999f) {
                int lx = Math.Max(workArea.Left + 8, Math.Min(workArea.Right - _imgW - 8, location.X));
                int ly = Math.Max(workArea.Top + 8, Math.Min(workArea.Bottom - _imgH - 8, location.Y));
                initLoc = new Point(lx, ly);
            }
            _imgLeft = initLoc.X;
            _imgTop = initLoc.Y;
            _imgLeftD = _imgLeft;
            _imgTopD = _imgTop;
            _desiredW = _imgW + GlowMargin * 2;
            _desiredH = _imgH + GlowMargin * 2;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            AutoSize = false;
            MinimumSize = new Size(1, 1);
            MaximumSize = new Size(32000, 32000);
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(_imgLeft - GlowMargin, _imgTop - GlowMargin, _desiredW, _desiredH);
            Cursor = Cursors.SizeAll;
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            var menu = new ContextMenuStrip();
            _topMostItem = new ToolStripMenuItem("窗口置顶", null, (s, e) => {
                TopMost = !TopMost;
                _topMostItem.Checked = TopMost;
            });
            _topMostItem.Checked = true;
            menu.Items.Add(_topMostItem);

            _showBorderItem = new ToolStripMenuItem("显示边框", null, (s, e) => {
                ShowBorder = !ShowBorder;
            });
            _showBorderItem.Checked = true;
            menu.Items.Add(_showBorderItem);
            menu.Items.Add(new ToolStripMenuItem("100% 原始大小", null, (s, e) => SetScale(1.0f, false)));
            if (_initialFitScale < 0.999f) {
                menu.Items.Add(new ToolStripMenuItem("适应屏幕大小", null, (s, e) => SetScale(_initialFitScale, false)));
            }

            var zoomAnchorMenu = new ToolStripMenuItem("缩放基准");
            _zoomCursorItem = new ToolStripMenuItem("鼠标中心", null, (s, e) => {
                if (_setZoomAnchor != null) _setZoomAnchor(PinZoomAnchor.Cursor);
            });
            _zoomTopLeftItem = new ToolStripMenuItem("窗口左上角", null, (s, e) => {
                if (_setZoomAnchor != null) _setZoomAnchor(PinZoomAnchor.TopLeft);
            });
            zoomAnchorMenu.DropDownItems.Add(_zoomCursorItem);
            zoomAnchorMenu.DropDownItems.Add(_zoomTopLeftItem);
            menu.Items.Add(zoomAnchorMenu);

            var opacityMenu = new ToolStripMenuItem("透明度");
            int[] opacities = new[] { 100, 80, 60, 40 };
            for (int i = 0; i < opacities.Length; i++) {
                int pct = opacities[i];
                opacityMenu.DropDownItems.Add(new ToolStripMenuItem(pct + "%", null, (s, e) => SetPinOpacity(pct / 100.0)));
            }
            menu.Items.Add(opacityMenu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("文字识别", null, (s, e) => {
                if (_onOcrRequested != null && !_disposing && !Disposing && !IsDisposed) {
                    // 必须传克隆副本，因为 ShowOcrWindow 负责释放传入的 Bitmap；
                    // 否则会误释放 _sourceImage，导致贴图重新获得焦点重绘时抛出 ArgumentException。
                    _onOcrRequested((Bitmap)_sourceImage.Clone());
                }
            }));
            _copyMenuItem = new ToolStripMenuItem("复制图片", null, (s, e) => CopyImage());
            _saveMenuItem = new ToolStripMenuItem("保存图片", null, (s, e) => SaveImage());
            menu.Items.Add(_copyMenuItem);
            menu.Items.Add(_saveMenuItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("关闭", null, (s, e) => Close()));
            menu.Items.Add(new ToolStripMenuItem("关闭全部贴图", null, (s, e) => {
                if (_onCloseAllRequested != null) _onCloseAllRequested();
            }));
            menu.Opening += (s, e) => RefreshMenuLabels();
            ContextMenuStrip = menu;

            _osdTimer = new System.Windows.Forms.Timer();
            _osdTimer.Interval = 900;
            _osdTimer.Tick += (s, e) => {
                _osdTimer.Stop();
                _osdText = null;
                RenderLayered();
            };
        }

        private void RefreshMenuLabels() {
            PinZoomAnchor anchor = _getZoomAnchor != null ? _getZoomAnchor() : PinZoomAnchor.Cursor;
            _zoomCursorItem.Checked = (anchor == PinZoomAnchor.Cursor);
            _zoomTopLeftItem.Checked = (anchor == PinZoomAnchor.TopLeft);

            string copyKey = FormatShortcutLabel(ScreenshotModule.PinCopyHotkeyId, "Ctrl+C");
            string saveKey = FormatShortcutLabel(ScreenshotModule.PinSaveHotkeyId, "Ctrl+S");
            _copyMenuItem.Text = string.Format("复制图片 ({0})", copyKey);
            _saveMenuItem.Text = string.Format("保存图片 ({0})", saveKey);
        }

        private string FormatShortcutLabel(string hotkeyId, string fallback) {
            if (_hotkeys == null) return fallback;
            HotkeyBinding b = _hotkeys.GetBinding(hotkeyId);
            return b.IsValid ? b.ToConfigString() : fallback;
        }

        private static Bitmap CreateOpaquePArgbClone(Bitmap src) {
            var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(src, 0, 0);
            }
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try {
                int stride = Math.Abs(data.Stride);
                byte[] buf = new byte[stride * bmp.Height];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < bmp.Height; y++) {
                    int row = y * stride;
                    for (int x = 0; x < bmp.Width; x++) {
                        buf[row + x * 4 + 3] = 255;
                    }
                }
                Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            } finally {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            if (!_disposing && !Disposing && !IsDisposed) {
                RenderLayered();
            }
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            if (_disposing || Disposing || IsDisposed) return;
            _isActive = true;
            RenderLayered();
        }

        protected override void OnActivated(EventArgs e) {
            base.OnActivated(e);
            if (_disposing || Disposing || IsDisposed) return;
            if (!_isActive) {
                _isActive = true;
                RenderLayered();
            }
        }

        protected override void OnDeactivate(EventArgs e) {
            base.OnDeactivate(e);
            if (_disposing || Disposing || IsDisposed) return;
            if (_isActive) {
                _isActive = false;
                RenderLayered();
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            _disposing = true;
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m) {
            if (m.Msg == WM_GETMINMAXINFO) {
                base.WndProc(ref m);
                var mmi = (MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(MINMAXINFO));
                mmi.ptMinTrackSize.X = 1;
                mmi.ptMinTrackSize.Y = 1;
                mmi.ptMaxSize.X = 32000;
                mmi.ptMaxSize.Y = 32000;
                mmi.ptMaxTrackSize.X = 32000;
                mmi.ptMaxTrackSize.Y = 32000;
                Marshal.StructureToPtr(mmi, m.LParam, true);
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_WINDOWPOSCHANGING && _desiredW > 0 && _desiredH > 0) {
                var wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                if ((wp.flags & SWP_NOSIZE) == 0 && (wp.cx != _desiredW || wp.cy != _desiredH)) {
                    wp.cx = _desiredW;
                    wp.cy = _desiredH;
                    Marshal.StructureToPtr(wp, m.LParam, true);
                }
            }
            if (m.Msg == WM_NCHITTEST) {
                int lparam = m.LParam.ToInt32();
                int sx = (short)(lparam & 0xFFFF);
                int sy = (short)((lparam >> 16) & 0xFFFF);
                // 柔光阴影最外缘不截获点击，避免干扰下层窗口交互；图像区与紧贴边界正常响应
                if (sx < _imgLeft - 1 || sx >= _imgLeft + _imgW + 1 ||
                    sy < _imgTop - 1 || sy >= _imgTop + _imgH + 1) {
                    m.Result = (IntPtr)HTTRANSPARENT;
                    return;
                }
            }
            base.WndProc(ref m);
        }

        /// <summary>
        /// 渲染包含外发光边框 + 缩放图像 + OSD 的 32 位预乘 Alpha 表面。
        /// 供 UpdateLayeredWindow 原子提交（单帧同步更新位置、尺寸与图像，根除缩放抽搐），也便于离线测试校验。
        /// </summary>
        public Bitmap RenderSurfaceBitmap() {
            int wndW = _imgW + GlowMargin * 2;
            int wndH = _imgH + GlowMargin * 2;
            var surface = new Bitmap(wndW, wndH, PixelFormat.Format32bppPArgb);

            if (_showBorder) {
                PaintSoftOuterGlow(surface, _imgW, _imgH, _isActive);
            }

            using (Graphics g = Graphics.FromImage(surface)) {
                bool isNative = Math.Abs(_scale - 1f) < 0.005f &&
                                _imgW == _sourceImage.Width &&
                                _imgH == _sourceImage.Height;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = isNative ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;

                var destRect = new Rectangle(GlowMargin, GlowMargin, _imgW, _imgH);
                g.DrawImage(
                    _sourceImage,
                    destRect,
                    0,
                    0,
                    _sourceImage.Width,
                    _sourceImage.Height,
                    GraphicsUnit.Pixel,
                    _wrapAttributes
                );

                if (!string.IsNullOrEmpty(_osdText)) {
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.PixelOffsetMode = PixelOffsetMode.Default;
                    using (var font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold)) {
                        SizeF sz = g.MeasureString(_osdText, font);
                        var bgRect = new RectangleF(GlowMargin + 6, GlowMargin + 6, sz.Width + 10, sz.Height + 4);
                        using (var bg = new SolidBrush(Color.FromArgb(196, 24, 24, 27)))
                        using (var fg = new SolidBrush(Color.White)) {
                            g.FillRectangle(bg, bgRect);
                            g.DrawString(_osdText, font, fg, GlowMargin + 11, GlowMargin + 8);
                        }
                    }
                }
            }

            return surface;
        }

        private static void PaintSoftOuterGlow(Bitmap surface, int imgW, int imgH, bool active) {
            int wndW = surface.Width;
            int wndH = surface.Height;
            int m = GlowMargin;

            // 柔和外发光（选中淡蓝、未选中淡灰），透明度克制不抢画面
            byte edgeR = active ? (byte)56 : (byte)165;
            byte edgeG = active ? (byte)156 : (byte)170;
            byte edgeB = active ? (byte)255 : (byte)180;
            byte edgeA = active ? (byte)155 : (byte)115;

            byte glowR = active ? (byte)30 : (byte)145;
            byte glowG = active ? (byte)136 : (byte)150;
            byte glowB = active ? (byte)229 : (byte)160;
            double maxGlowA = active ? 105.0 : 76.0;

            var rect = new Rectangle(0, 0, wndW, wndH);
            BitmapData data = surface.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try {
                int stride = Math.Abs(data.Stride);
                byte[] buf = new byte[stride * wndH];
                int innerRight = m + imgW - 1;
                int innerBottom = m + imgH - 1;

                for (int y = 0; y < wndH; y++) {
                    bool inInnerY = (y >= m && y <= innerBottom);
                    int dy = y < m ? (m - y) : (y > innerBottom ? (y - innerBottom) : 0);
                    int row = y * stride;

                    for (int x = 0; x < wndW; x++) {
                        if (inInnerY && x >= m && x <= innerRight) {
                            // 直接跳过图像内部区域
                            x = innerRight;
                            continue;
                        }

                        int dx = x < m ? (m - x) : (x > innerRight ? (x - innerRight) : 0);
                        double dist = Math.Sqrt(dx * dx + dy * dy);
                        if (dist > m + 0.25) continue;

                        byte r, g, b, a;
                        if (dist <= 1.05) {
                            r = edgeR;
                            g = edgeG;
                            b = edgeB;
                            a = edgeA;
                        } else {
                            double t = 1.0 - (dist - 1.0) / (m - 0.5);
                            if (t <= 0.0) continue;
                            double falloff = t * t;
                            int alphaInt = (int)Math.Round(maxGlowA * falloff);
                            if (alphaInt <= 0) continue;
                            if (alphaInt > 255) alphaInt = 255;
                            r = glowR;
                            g = glowG;
                            b = glowB;
                            a = (byte)alphaInt;
                        }

                        int idx = row + x * 4;
                        // 预乘 Alpha (BGRA)
                        buf[idx] = (byte)((b * a + 127) / 255);
                        buf[idx + 1] = (byte)((g * a + 127) / 255);
                        buf[idx + 2] = (byte)((r * a + 127) / 255);
                        buf[idx + 3] = a;
                    }
                }

                Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            } finally {
                surface.UnlockBits(data);
            }
        }

        private void RenderLayered() {
            if (_disposing || Disposing || !IsHandleCreated || IsDisposed) return;

            _desiredW = _imgW + GlowMargin * 2;
            _desiredH = _imgH + GlowMargin * 2;

            using (Bitmap surface = RenderSurfaceBitmap()) {
                IntPtr screenDc = IntPtr.Zero;
                IntPtr memDc = IntPtr.Zero;
                IntPtr hBitmap = IntPtr.Zero;
                IntPtr oldBmp = IntPtr.Zero;
                try {
                    screenDc = GetDC(IntPtr.Zero);
                    memDc = CreateCompatibleDC(screenDc);
                    hBitmap = surface.GetHbitmap(Color.FromArgb(0));
                    oldBmp = SelectObject(memDc, hBitmap);

                    var ptDst = new POINT { X = _imgLeft - GlowMargin, Y = _imgTop - GlowMargin };
                    var sizeWnd = new SIZE { cx = surface.Width, cy = surface.Height };
                    var ptSrc = new POINT { X = 0, Y = 0 };
                    var blend = new BLENDFUNCTION {
                        BlendOp = AC_SRC_OVER,
                        BlendFlags = 0,
                        SourceConstantAlpha = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(_pinOpacity * 255.0))),
                        AlphaFormat = AC_SRC_ALPHA
                    };

                    // 单次原子提交新坐标、新尺寸与新图像，彻底消除鼠标中心缩放时的位置/重绘错帧抽搐
                    UpdateLayeredWindow(
                        Handle,
                        screenDc,
                        ref ptDst,
                        ref sizeWnd,
                        memDc,
                        ref ptSrc,
                        0,
                        ref blend,
                        ULW_ALPHA
                    );
                } finally {
                    if (oldBmp != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldBmp);
                    if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                    if (memDc != IntPtr.Zero) DeleteDC(memDc);
                    if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        private void MoveFast(int nextImgLeft, int nextImgTop) {
            _imgLeft = nextImgLeft;
            _imgTop = nextImgTop;
            _imgLeftD = nextImgLeft;
            _imgTopD = nextImgTop;
            if (IsHandleCreated && !IsDisposed) {
                SetWindowPos(
                    Handle,
                    IntPtr.Zero,
                    _imgLeft - GlowMargin,
                    _imgTop - GlowMargin,
                    0,
                    0,
                    SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
                );
            }
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) {
                _dragging = true;
                _movedDuringDrag = false;
                _dragStartCursor = Cursor.Position;
                _dragStartImgLeft = _imgLeft;
                _dragStartImgTop = _imgTop;
                Capture = true;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (_dragging) {
                Point cur = Cursor.Position;
                int dx = cur.X - _dragStartCursor.X;
                int dy = cur.Y - _dragStartCursor.Y;
                if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2) {
                    _movedDuringDrag = true;
                }
                MoveFast(_dragStartImgLeft + dx, _dragStartImgTop + dy);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _dragging) {
                _dragging = false;
                Capture = false;
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e) {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && !_movedDuringDrag) {
                Close();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e) {
            base.OnMouseWheel(e);
            bool ctrl = (Control.ModifierKeys & Keys.Control) == Keys.Control;
            if (ctrl) {
                double delta = e.Delta > 0 ? 0.1 : -0.1;
                SetPinOpacity(_pinOpacity + delta);
            } else {
                float step = e.Delta > 0 ? 0.1f : -0.1f;
                float next = _scale + step;
                // 靠近 100% 时吸附到精确 1.0，便于从非整数初始比例（如 33%）滚回原始大小
                if (Math.Abs(next - 1.0f) < 0.045f) {
                    next = 1.0f;
                }
                SetScale(next, true);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);

            if (MatchesHotkey(ScreenshotModule.PinCloseHotkeyId, e, Keys.Escape, false, false, false)) {
                Close();
                e.Handled = true;
                return;
            }
            if (MatchesHotkey(ScreenshotModule.PinCopyHotkeyId, e, Keys.C, true, false, false)) {
                CopyImage();
                e.Handled = true;
                return;
            }
            if (MatchesHotkey(ScreenshotModule.PinSaveHotkeyId, e, Keys.S, true, false, false)) {
                SaveImage();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) {
                int step = e.Shift ? 10 : 1;
                int dx = e.KeyCode == Keys.Left ? -step : (e.KeyCode == Keys.Right ? step : 0);
                int dy = e.KeyCode == Keys.Up ? -step : (e.KeyCode == Keys.Down ? step : 0);
                MoveFast(_imgLeft + dx, _imgTop + dy);
                e.Handled = true;
            }
        }

        private bool MatchesHotkey(string id, KeyEventArgs e, Keys fallbackKey, bool fbCtrl, bool fbAlt, bool fbShift) {
            if (_hotkeys != null) {
                return _hotkeys.Matches(id, e);
            }
            return e.KeyCode == fallbackKey && e.Control == fbCtrl && e.Alt == fbAlt && e.Shift == fbShift;
        }

        public void SetScale(float nextScale) {
            SetScale(nextScale, false);
        }

        public void SetScale(float nextScale, bool fromWheel) {
            SetScale(nextScale, fromWheel, null);
        }

        public void SetScale(float nextScale, bool fromWheel, Point? explicitAnchorScreenPt) {
            if (_disposing || Disposing || IsDisposed) return;
            float minScale = Math.Min(0.25f, _initialFitScale);
            if (nextScale < minScale) nextScale = minScale;
            if (nextScale > 4.0f) nextScale = 4.0f;

            // 限制超大长图无限放大导致 GDI/内存暴涨（单边上限 6000×12000，总面积上限 3200 万像素）
            double maxByW = 6000.0 / _sourceImage.Width;
            double maxByH = 12000.0 / _sourceImage.Height;
            double maxByArea = Math.Sqrt(32000000.0 / ((double)_sourceImage.Width * _sourceImage.Height));
            float hardMax = (float)Math.Max(1.0, Math.Min(4.0, Math.Min(maxByW, Math.Min(maxByH, maxByArea))));
            if (nextScale > hardMax) nextScale = hardMax;

            if (Math.Abs(nextScale - _scale) < 0.001f) return;

            int newW = Math.Max(1, (int)Math.Round(_sourceImage.Width * nextScale));
            int newH = Math.Max(1, (int)Math.Round(_sourceImage.Height * nextScale));

            PinZoomAnchor anchor = _getZoomAnchor != null ? _getZoomAnchor() : PinZoomAnchor.Cursor;

            if (fromWheel && anchor == PinZoomAnchor.Cursor) {
                Point cur = explicitAnchorScreenPt.HasValue ? explicitAnchorScreenPt.Value : Cursor.Position;
                double u = (cur.X - _imgLeftD) / _scale;
                double v = (cur.Y - _imgTopD) / _scale;
                if (u < 0.0) u = 0.0;
                if (u > _sourceImage.Width) u = _sourceImage.Width;
                if (v < 0.0) v = 0.0;
                if (v > _sourceImage.Height) v = _sourceImage.Height;

                _imgLeftD = cur.X - u * nextScale;
                _imgTopD = cur.Y - v * nextScale;
                _imgLeft = (int)Math.Round(_imgLeftD);
                _imgTop = (int)Math.Round(_imgTopD);
            } else if (!fromWheel && anchor == PinZoomAnchor.Cursor) {
                // 菜单点击 100% / 适应屏幕时按图像中心缩放
                double cx = _imgLeftD + _imgW * 0.5;
                double cy = _imgTopD + _imgH * 0.5;
                _imgLeftD = cx - newW * 0.5;
                _imgTopD = cy - newH * 0.5;
                _imgLeft = (int)Math.Round(_imgLeftD);
                _imgTop = (int)Math.Round(_imgTopD);
            }
            // PinZoomAnchor.TopLeft 时保持 _imgLeft / _imgTop 不动

            _scale = nextScale;
            _imgW = newW;
            _imgH = newH;
            _osdText = string.Format("{0}%", (int)Math.Round(_scale * 100));
            _osdTimer.Stop();
            _osdTimer.Start();
            RenderLayered();
        }

        private void SetPinOpacity(double nextOpacity) {
            if (nextOpacity < 0.2) nextOpacity = 0.2;
            if (nextOpacity > 1.0) nextOpacity = 1.0;
            _pinOpacity = nextOpacity;
            _osdText = string.Format("透明度 {0}%", (int)Math.Round(nextOpacity * 100));
            _osdTimer.Stop();
            _osdTimer.Start();
            RenderLayered();
        }

        private void CopyImage() {
            try {
                Clipboard.SetImage(_sourceImage);
                _osdText = "已复制";
                _osdTimer.Stop();
                _osdTimer.Start();
                RenderLayered();
            } catch {
            }
        }

        private void SaveImage() {
            SaveImageDialogHelper.ShowAndSave(this, _sourceImage);
        }

        protected override void Dispose(bool disposing) {
            _disposing = true;
            if (disposing) {
                _osdTimer.Stop();
            }
            // 先销毁窗口句柄，再释放位图资源，避免 DestroyWindow 触发 WM_ACTIVATE(WA_INACTIVE) 回调到已释放的 _sourceImage
            base.Dispose(disposing);
            if (disposing) {
                _osdTimer.Dispose();
                if (ContextMenuStrip != null) {
                    ContextMenuStrip.Dispose();
                }
                _wrapAttributes.Dispose();
                _sourceImage.Dispose();
            }
        }
    }

    internal static class SaveImageDialogHelper {
        public static bool ShowAndSave(IWin32Window owner, Bitmap bitmap) {
            using (var dlg = new SaveFileDialog()) {
                dlg.Title = "保存截图";
                dlg.Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg)|*.jpg|BMP 图片 (*.bmp)|*.bmp";
                dlg.DefaultExt = "png";
                dlg.FileName = "PersonalHub_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                if (dlg.ShowDialog(owner) != DialogResult.OK) {
                    return false;
                }

                try {
                    string ext = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant();
                    ImageFormat fmt = ImageFormat.Png;
                    if (ext == ".jpg" || ext == ".jpeg") fmt = ImageFormat.Jpeg;
                    else if (ext == ".bmp") fmt = ImageFormat.Bmp;
                    bitmap.Save(dlg.FileName, fmt);
                    return true;
                } catch (Exception ex) {
                    MessageBox.Show(owner, "保存失败：" + ex.Message, "PersonalHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }
        }
    }
}
