using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;
using PersonalHub.Core.Platform;
using PersonalHub.Modules.Ocr;

namespace PersonalHub.Modules.Screenshot {
    internal sealed class DelayCountdownPill : Form {
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOPMOST = 0x00000008;

        private string _text = "延时截图：3 秒";

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle = (cp.ExStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOPMOST) & ~WS_EX_APPWINDOW;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation {
            get { return true; }
        }

        public DelayCountdownPill() {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(176, 34);
            BackColor = Color.FromArgb(24, 24, 27);

            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + 16);
        }

        public void SetSecondsRemaining(int seconds) {
            _text = string.Format("延时截图：{0} 秒", seconds);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.Clear(Color.FromArgb(24, 24, 27));

            g.SmoothingMode = SmoothingMode.None;
            using (var border = new Pen(Color.FromArgb(56, 158, 255), 1f)) {
                g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var dot = new SolidBrush(Color.FromArgb(34, 197, 94))) {
                g.FillEllipse(dot, 14, 12, 10, 10);
            }

            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var font = new Font("Microsoft YaHei UI", 9.25f, FontStyle.Bold))
            using (var fg = new SolidBrush(Color.White)) {
                SizeF sz = g.MeasureString(_text, font);
                g.DrawString(_text, font, fg, 31, (Height - sz.Height) / 2f);
            }
        }
    }

    internal sealed class ScreenshotModule : ITrayModule {
        public const string ScreenshotScope = "screenshot";
        public const string PinScope = "pin";

        public const string CaptureHotkeyId = "screenshot.capture";
        public const string DelayCaptureHotkeyId = "screenshot.delayCapture";
        public const string ToggleCursorHotkeyId = "screenshot.toggleCursor";
        public const string CopyColorHotkeyId = "screenshot.copyColor";
        public const string ToggleColorModeHotkeyId = "screenshot.toggleColorMode";
        public const string UndoHotkeyId = "screenshot.undo";
        public const string SaveHotkeyId = "screenshot.save";
        public const string CopyHotkeyId = "screenshot.copy";
        public const string CancelHotkeyId = "screenshot.cancel";

        public const string PinCloseHotkeyId = "pin.close";
        public const string PinCopyHotkeyId = "pin.copy";
        public const string PinSaveHotkeyId = "pin.save";

        private static readonly HotkeyBinding DefaultCaptureBinding = new HotkeyBinding(HotkeyBinding.ModAlt, Keys.A);
        private static readonly HotkeyBinding DefaultDelayCaptureBinding = new HotkeyBinding(HotkeyBinding.ModAlt | HotkeyBinding.ModShift, Keys.A);

        private readonly Icon _windowIcon;
        private readonly HotkeyManager _hotkeys;
        private readonly AppSettings _settings;
        private readonly ToolStripMenuItem _captureMenuItem;
        private readonly List<PinWindow> _pinWindows = new List<PinWindow>();
        private readonly System.Windows.Forms.Timer _menuDelayTimer;
        private readonly System.Windows.Forms.Timer _countdownTimer;
        private readonly System.Windows.Forms.Timer _postHideCaptureTimer;

        private CaptureOverlayForm _activeOverlay;
        private ScrollCaptureWindow _activeScrollWindow;
        private DelayCountdownPill _countdownPill;
        private ScrollBorderForm _countdownBorder;
        private Rectangle? _pendingDelayRegion;
        private Action<Rectangle> _recordRegionHandler;
        private int _countdownRemaining;
        private bool _disposed;

        public void SetRecordRegionHandler(Action<Rectangle> handler) {
            _recordRegionHandler = handler;
        }

        public string Name {
            get { return "截图"; }
        }

        public bool CaptureCursor {
            get { return _settings.CaptureCursor; }
            set {
                if (_settings.CaptureCursor == value) return;
                _settings.CaptureCursor = value;
                _settings.Save();
            }
        }

        public PinZoomAnchor ZoomAnchor {
            get { return _settings.PinZoomAnchor; }
            set {
                if (_settings.PinZoomAnchor == value) return;
                _settings.PinZoomAnchor = value;
                _settings.Save();
            }
        }

        public OcrEngineMode OcrEngineMode {
            get { return _settings.OcrEngineMode; }
            set {
                if (_settings.OcrEngineMode == value) return;
                _settings.OcrEngineMode = value;
                OcrService.EngineMode = value;
                _settings.Save();
            }
        }

        public int DelaySeconds {
            get { return AppSettings.ClampDelaySeconds(_settings.DelaySeconds); }
            set {
                int clamped = AppSettings.ClampDelaySeconds(value);
                if (_settings.DelaySeconds == clamped) return;
                _settings.DelaySeconds = clamped;
                _settings.Save();
            }
        }

        public event Action StatusChanged;

        public ScreenshotModule(Icon windowIcon, HotkeyManager hotkeyManager, AppSettings settings) {
            _windowIcon = windowIcon;
            _hotkeys = hotkeyManager;
            _settings = settings ?? new AppSettings(null);
            OcrService.EngineMode = _settings.OcrEngineMode;

            _menuDelayTimer = new System.Windows.Forms.Timer();
            _menuDelayTimer.Interval = 120;
            _menuDelayTimer.Tick += (s, e) => {
                _menuDelayTimer.Stop();
                StartCapture();
            };

            _countdownTimer = new System.Windows.Forms.Timer();
            _countdownTimer.Interval = 1000;
            _countdownTimer.Tick += OnCountdownTick;

            _postHideCaptureTimer = new System.Windows.Forms.Timer();
            _postHideCaptureTimer.Interval = 45;
            _postHideCaptureTimer.Tick += (s, e) => {
                _postHideCaptureTimer.Stop();
                Rectangle? presetRegion = _pendingDelayRegion;
                _pendingDelayRegion = null;
                StartCapture(presetRegion);
            };

            _captureMenuItem = new ToolStripMenuItem("截图", null, (s, e) => _menuDelayTimer.Start());
        }

        public void Start() {
            if (_disposed) return;

            // 全局可热切换热键
            _hotkeys.Register(CaptureHotkeyId, Name, "区域截图", DefaultCaptureBinding, () => StartCapture(null));
            _hotkeys.Register(DelayCaptureHotkeyId, Name, "延时截图", DefaultDelayCaptureBinding, () => StartDelayedCapture(DelaySeconds, null));

            // 截图窗口内可热切换热键（严格 1 对 1）
            _hotkeys.RegisterLocal(ToggleCursorHotkeyId, ScreenshotScope, Name, "显示/隐藏鼠标指针", new HotkeyBinding(0, Keys.A));
            _hotkeys.RegisterLocal(CopyColorHotkeyId, ScreenshotScope, Name, "复制光标处颜色值", new HotkeyBinding(0, Keys.C));
            _hotkeys.RegisterLocal(ToggleColorModeHotkeyId, ScreenshotScope, Name, "切换 HEX / RGB 格式", new HotkeyBinding(0, Keys.ShiftKey));
            _hotkeys.RegisterLocal(UndoHotkeyId, ScreenshotScope, Name, "撤销标注", new HotkeyBinding(HotkeyBinding.ModControl, Keys.Z));
            _hotkeys.RegisterLocal(SaveHotkeyId, ScreenshotScope, Name, "保存截图", new HotkeyBinding(HotkeyBinding.ModControl, Keys.S));
            _hotkeys.RegisterLocal(CopyHotkeyId, ScreenshotScope, Name, "复制到剪贴板", new HotkeyBinding(0, Keys.Return));
            _hotkeys.RegisterLocal(CancelHotkeyId, ScreenshotScope, Name, "取消截图", new HotkeyBinding(0, Keys.Escape));

            // 贴图窗口内可热切换热键（严格 1 对 1）
            _hotkeys.RegisterLocal(PinCloseHotkeyId, PinScope, "贴图", "关闭当前贴图", new HotkeyBinding(0, Keys.Escape));
            _hotkeys.RegisterLocal(PinCopyHotkeyId, PinScope, "贴图", "复制贴图", new HotkeyBinding(HotkeyBinding.ModControl, Keys.C));
            _hotkeys.RegisterLocal(PinSaveHotkeyId, PinScope, "贴图", "保存贴图", new HotkeyBinding(HotkeyBinding.ModControl, Keys.S));

            var handler = StatusChanged;
            if (handler != null) handler();
        }

        public ToolStripItem[] BuildMenuItems() {
            return new ToolStripItem[] { _captureMenuItem };
        }

        public HotkeyEntry[] GetHotkeyEntries() {
            // 严格遵守 1 对 1 规则：每行只放一个固定鼠标/方向键操作和一个对应动作，严禁多对多合并
            return new HotkeyEntry[] {
                new HotkeyEntry(Name, "左键双击选区", "贴到屏幕"),
                new HotkeyEntry(Name, "中键单击选区", "复制到剪贴板"),
                new HotkeyEntry(Name, "方向键", "微调选区 1px"),
                new HotkeyEntry(Name, "Shift + 方向键", "微调选区 10px"),
                new HotkeyEntry("贴图", "左键双击", "关闭当前贴图"),
                new HotkeyEntry("贴图", "鼠标滚轮", "缩放贴图"),
                new HotkeyEntry("贴图", "Ctrl + 鼠标滚轮", "调整透明度"),
                new HotkeyEntry("贴图", "方向键", "微调位置 1px"),
                new HotkeyEntry("贴图", "Shift + 方向键", "微调位置 10px")
            };
        }

        public string GetStatusText() {
            HotkeyInfo info = _hotkeys.GetInfo(CaptureHotkeyId);
            if (info == null) return "截图";
            return info.IsRegistered
                ? ("截图 " + info.CurrentBinding.ToConfigString())
                : "截图热键被占用";
        }

        public void StartDelayedCapture(int seconds, Rectangle? presetRegion) {
            if (_disposed) return;
            seconds = AppSettings.ClampDelaySeconds(seconds);

            // 若倒计时正在进行且未传新选区，再次触发视为取消当前倒计时
            if (!presetRegion.HasValue && (_countdownTimer.Enabled || _postHideCaptureTimer.Enabled)) {
                CancelDelayedCapture();
                return;
            }
            CancelDelayedCapture();

            if (_activeOverlay != null && !_activeOverlay.IsDisposed) {
                _activeOverlay.Activate();
                return;
            }
            if (_activeScrollWindow != null && !_activeScrollWindow.IsDisposed) {
                _activeScrollWindow.Activate();
                return;
            }

            _pendingDelayRegion = presetRegion;
            _countdownRemaining = seconds;

            if (presetRegion.HasValue) {
                _countdownBorder = new ScrollBorderForm(presetRegion.Value);
                _countdownBorder.Show();
            }

            _countdownPill = new DelayCountdownPill();
            _countdownPill.SetSecondsRemaining(_countdownRemaining);
            _countdownPill.Show();
            _countdownTimer.Start();
        }

        private void StartRegionDelayCapture(Rectangle screenRect) {
            if (_disposed) return;
            StartDelayedCapture(DelaySeconds, screenRect);
        }

        private void OnCountdownTick(object sender, EventArgs e) {
            _countdownRemaining--;
            if (_countdownRemaining > 0) {
                if (_countdownPill != null && !_countdownPill.IsDisposed) {
                    _countdownPill.SetSecondsRemaining(_countdownRemaining);
                }
                return;
            }

            _countdownTimer.Stop();
            CloseCountdownVisuals();
            // 给 DWM 约 45ms 完成合成，确保倒计时条与蓝框完全消失后再抓屏，同时不打断已弹出的右键菜单
            _postHideCaptureTimer.Start();
        }

        private void CancelDelayedCapture() {
            _countdownTimer.Stop();
            _postHideCaptureTimer.Stop();
            _pendingDelayRegion = null;
            CloseCountdownVisuals();
        }

        private void CloseCountdownVisuals() {
            DelayCountdownPill pill = _countdownPill;
            _countdownPill = null;
            if (pill != null && !pill.IsDisposed) {
                pill.Hide();
                pill.Close();
                if (!pill.IsDisposed) pill.Dispose();
            }

            ScrollBorderForm border = _countdownBorder;
            _countdownBorder = null;
            if (border != null && !border.IsDisposed) {
                border.Hide();
                border.Close();
                if (!border.IsDisposed) border.Dispose();
            }
        }

        public void StartCapture() {
            StartCapture(null);
        }

        public void StartRecordRegionPicker(Action<Rectangle> onPicked) {
            StartCaptureCore(null, true, onPicked);
        }

        public void StartCapture(Rectangle? initialSelectionScreenRect) {
            StartCaptureCore(initialSelectionScreenRect, false, _recordRegionHandler);
        }

        private void StartCaptureCore(
            Rectangle? initialSelectionScreenRect,
            bool recordPickerMode,
            Action<Rectangle> onStartRecord
        ) {
            if (_disposed) return;
            CancelDelayedCapture();

            if (_activeOverlay != null && !_activeOverlay.IsDisposed) {
                _activeOverlay.Activate();
                return;
            }
            if (_activeScrollWindow != null && !_activeScrollWindow.IsDisposed) {
                _activeScrollWindow.Activate();
                return;
            }

            Rectangle virtualScreen = SystemInformation.VirtualScreen;
            List<Rectangle> windowRects = WindowDetector.CaptureWindowBounds(virtualScreen, IntPtr.Zero);
            CapturedCursor capturedCursor = CapturedCursor.Capture(virtualScreen);

            var screenBitmap = new Bitmap(virtualScreen.Width, virtualScreen.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(screenBitmap)) {
                g.CopyFromScreen(virtualScreen.Location, Point.Empty, virtualScreen.Size, CopyPixelOperation.SourceCopy);
            }

            var overlay = new CaptureOverlayForm(
                virtualScreen,
                screenBitmap,
                windowRects,
                capturedCursor,
                CaptureCursor,
                _hotkeys,
                _windowIcon,
                CreatePinWindow,
                ShowOcrWindow,
                StartScrollWindow,
                StartRegionDelayCapture,
                onStartRecord,
                initialSelectionScreenRect,
                recordPickerMode
            );
            overlay.FormClosed += (s, e) => {
                if (_activeOverlay == overlay) {
                    _activeOverlay = null;
                }
                overlay.Dispose();
            };
            _activeOverlay = overlay;
            overlay.Show();
            overlay.Activate();
        }

        private void StartScrollWindow(Rectangle screenRect) {
            if (_disposed) return;
            var scrollWin = new ScrollCaptureWindow(screenRect, _windowIcon, CreatePinWindow, ShowOcrWindow);
            scrollWin.FormClosed += (s, e) => {
                if (_activeScrollWindow == scrollWin) {
                    _activeScrollWindow = null;
                }
                scrollWin.Dispose();
            };
            _activeScrollWindow = scrollWin;
            scrollWin.Show();
            scrollWin.Activate();
        }

        private void CreatePinWindow(Bitmap bitmap, Point screenLocation) {
            using (bitmap) {
                if (_disposed) return;
                var pin = new PinWindow(
                    bitmap,
                    screenLocation,
                    _windowIcon,
                    _hotkeys,
                    () => ZoomAnchor,
                    val => { ZoomAnchor = val; },
                    ShowOcrWindow,
                    CloseAllPins
                );
                _pinWindows.Add(pin);
                pin.FormClosed += (s, e) => {
                    _pinWindows.Remove(pin);
                    pin.Dispose();
                };
                pin.Show();
            }
        }

        private void ShowOcrWindow(Bitmap bitmap) {
            using (bitmap) {
                if (_disposed) return;
                var win = new OcrResultWindow(bitmap, _windowIcon);
                win.FormClosed += (s, e) => win.Dispose();
                win.Show();
                win.Activate();
            }
        }

        private void CloseAllPins() {
            PinWindow[] snapshot = _pinWindows.ToArray();
            _pinWindows.Clear();
            for (int i = 0; i < snapshot.Length; i++) {
                if (!snapshot[i].IsDisposed) {
                    snapshot[i].Close();
                }
            }
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;

            CancelDelayedCapture();
            _menuDelayTimer.Stop();
            _menuDelayTimer.Dispose();
            _countdownTimer.Dispose();
            _postHideCaptureTimer.Dispose();

            if (_activeOverlay != null && !_activeOverlay.IsDisposed) {
                CaptureOverlayForm ov = _activeOverlay;
                _activeOverlay = null;
                ov.Close();
                if (!ov.IsDisposed) ov.Dispose();
            }

            if (_activeScrollWindow != null && !_activeScrollWindow.IsDisposed) {
                ScrollCaptureWindow sw = _activeScrollWindow;
                _activeScrollWindow = null;
                sw.Close();
                if (!sw.IsDisposed) sw.Dispose();
            }

            CloseAllPins();
        }
    }
}
