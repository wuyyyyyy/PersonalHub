using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PersonalHub.Modules.Screenshot {
    internal sealed class ScrollBorderForm : Form {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int BorderThickness = 2;

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle = (cp.ExStyle | WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation {
            get { return true; }
        }

        public ScrollBorderForm(Rectangle targetScreenRect) {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            // 外扩 2px 确保边框本身不会被 CopyFromScreen 截进画面
            Bounds = Rectangle.Inflate(targetScreenRect, BorderThickness, BorderThickness);
            BackColor = Color.Fuchsia;
            TransparencyKey = Color.Fuchsia;
        }

        protected override void OnPaint(PaintEventArgs e) {
            using (var pen = new Pen(Color.FromArgb(30, 136, 229), BorderThickness)) {
                e.Graphics.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
            }
        }
    }

    internal sealed class ScrollCaptureWindow : Form {
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const int WheelNotch = -120;

        // 混合采样策略：空闲 200ms 兜底（兼容拖滚动条/键盘翻页），监听到滚轮瞬间提频至 40ms 持续 600ms
        private const int IdleSampleIntervalMs = 200;
        private const int BurstSampleIntervalMs = 40;
        private const int BurstDurationMs = 600;
        private const int AutoWheelIntervalMs = 360;
        private const int PreviewThrottleMs = 150;
        private const int AutoStopNoChangeMs = 1200;
        private const int AutoStopFailMs = 1100;

        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_MOUSEHWHEEL = 0x020E;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private readonly Rectangle _captureRect;
        private readonly Icon _windowIcon;
        private readonly Action<Bitmap, Point> _onPin;
        private readonly Action<Bitmap> _onOcr;
        private readonly ScrollBorderForm _borderForm;
        private readonly ScrollStitcher _stitcher = new ScrollStitcher();
        private readonly System.Windows.Forms.Timer _captureTimer;
        private readonly System.Windows.Forms.Timer _wheelTimer;
        private readonly Bitmap _reusableFrame;
        private readonly LowLevelMouseProc _mouseHookProc;

        private readonly PictureBox _previewBox;
        private readonly Label _statusLabel;
        private readonly Button _autoScrollBtn;
        private readonly Button _doneBtn;
        private readonly Button _copyBtn;
        private readonly Button _pinBtn;
        private readonly Button _saveBtn;
        private readonly Button _ocrBtn;
        private readonly Button _cancelBtn;

        private IntPtr _mouseHook = IntPtr.Zero;
        private bool _autoScrolling;
        private DateTime _burstUntilUtc = DateTime.MinValue;
        private DateTime _noChangeSinceUtc = DateTime.MinValue;
        private DateTime _failSinceUtc = DateTime.MinValue;
        private bool _finished;
        private bool _previewDirty;
        private DateTime _lastPreviewUpdate = DateTime.MinValue;
        private Bitmap _finalResult;

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle = (cp.ExStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
                return cp;
            }
        }

        public ScrollCaptureWindow(
            Rectangle captureScreenRect,
            Icon windowIcon,
            Action<Bitmap, Point> onPin,
            Action<Bitmap> onOcr
        ) {
            _captureRect = captureScreenRect;
            _windowIcon = windowIcon;
            _onPin = onPin;
            _onOcr = onOcr;
            _mouseHookProc = MouseHookCallback;

            Text = "长截图 - PersonalHub";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(216, 410);
            BackColor = Color.FromArgb(28, 28, 32);
            ForeColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 8.75f);
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            Rectangle workArea = Screen.FromRectangle(captureScreenRect).WorkingArea;
            int px = captureScreenRect.Right + 10;
            if (px + Width > workArea.Right) {
                px = Math.Max(workArea.Left + 6, captureScreenRect.Left - Width - 10);
            }
            int py = Math.Max(workArea.Top + 6, Math.Min(workArea.Bottom - Height - 6, captureScreenRect.Top));
            Location = new Point(px, py);

            _statusLabel = new Label {
                Dock = DockStyle.Top,
                Height = 40,
                Padding = new Padding(8, 6, 8, 2),
                ForeColor = Color.FromArgb(229, 231, 235),
                Text = "滚动滚轮或点“自动滚动”"
            };

            _previewBox = new PictureBox {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(18, 18, 22),
                SizeMode = PictureBoxSizeMode.Zoom,
                BorderStyle = BorderStyle.FixedSingle
            };
            var previewHost = new Panel {
                Dock = DockStyle.Fill,
                Padding = new Padding(8, 2, 8, 6)
            };
            previewHost.Controls.Add(_previewBox);

            var buttonPanel = new FlowLayoutPanel {
                Dock = DockStyle.Bottom,
                Height = 114,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(8, 4, 8, 8),
                WrapContents = true
            };

            _autoScrollBtn = MakeButton("自动滚动", 90, Color.FromArgb(30, 136, 229));
            _doneBtn = MakeButton("完成", 90, Color.FromArgb(34, 197, 94));
            _copyBtn = MakeButton("复制", 90, Color.FromArgb(34, 197, 94));
            _pinBtn = MakeButton("贴图", 90, Color.FromArgb(30, 136, 229));
            _saveBtn = MakeButton("保存", 90, Color.FromArgb(63, 63, 70));
            _ocrBtn = MakeButton("文字识别", 90, Color.FromArgb(63, 63, 70));
            _cancelBtn = MakeButton("取消", 186, Color.FromArgb(63, 63, 70));

            _autoScrollBtn.Click += (s, e) => ToggleAutoScroll();
            _doneBtn.Click += (s, e) => FinishCapture();
            _copyBtn.Click += (s, e) => CopyAndClose();
            _pinBtn.Click += (s, e) => PinAndClose();
            _saveBtn.Click += (s, e) => SaveAndClose();
            _ocrBtn.Click += (s, e) => OcrAndClose();
            _cancelBtn.Click += (s, e) => Close();

            _copyBtn.Visible = false;
            _pinBtn.Visible = false;
            _saveBtn.Visible = false;
            _ocrBtn.Visible = false;

            buttonPanel.Controls.Add(_autoScrollBtn);
            buttonPanel.Controls.Add(_doneBtn);
            buttonPanel.Controls.Add(_copyBtn);
            buttonPanel.Controls.Add(_pinBtn);
            buttonPanel.Controls.Add(_saveBtn);
            buttonPanel.Controls.Add(_ocrBtn);
            buttonPanel.Controls.Add(_cancelBtn);

            Controls.Add(previewHost);
            Controls.Add(buttonPanel);
            Controls.Add(_statusLabel);

            _borderForm = new ScrollBorderForm(captureScreenRect);
            _borderForm.Show();

            _reusableFrame = new Bitmap(_captureRect.Width, _captureRect.Height, PixelFormat.Format32bppArgb);

            _captureTimer = new System.Windows.Forms.Timer();
            _captureTimer.Interval = IdleSampleIntervalMs;
            _captureTimer.Tick += OnCaptureTick;

            _wheelTimer = new System.Windows.Forms.Timer();
            _wheelTimer.Interval = AutoWheelIntervalMs;
            _wheelTimer.Tick += OnAutoWheelTick;

            Shown += (s, e) => {
                InstallMouseHook();
                CaptureCurrentFrame(false);
                _captureTimer.Start();
            };
        }

        private void InstallMouseHook() {
            if (_mouseHook != IntPtr.Zero || _finished) return;
            try {
                using (Process proc = Process.GetCurrentProcess())
                using (ProcessModule mod = proc.MainModule) {
                    IntPtr hMod = mod != null ? GetModuleHandle(mod.ModuleName) : IntPtr.Zero;
                    _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, hMod, 0);
                }
            } catch {
                _mouseHook = IntPtr.Zero;
            }
        }

        private void UninstallMouseHook() {
            if (_mouseHook != IntPtr.Zero) {
                UnhookWindowsHookEx(_mouseHook);
                _mouseHook = IntPtr.Zero;
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam) {
            if (nCode >= 0 && !_finished) {
                int msg = wParam.ToInt32();
                if (msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL) {
                    TriggerBurstSampling();
                }
            }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        public void TriggerBurstSampling() {
            if (_finished || IsDisposed) return;
            _burstUntilUtc = DateTime.UtcNow.AddMilliseconds(BurstDurationMs);
            if (_captureTimer.Interval != BurstSampleIntervalMs) {
                _captureTimer.Interval = BurstSampleIntervalMs;
            }
        }

        public int CurrentSampleIntervalMs {
            get { return _captureTimer.Interval; }
        }

        public bool IsMouseHookActive {
            get { return _mouseHook != IntPtr.Zero; }
        }

        private static Button MakeButton(string text, int width, Color backColor) {
            var btn = new Button {
                Text = text,
                Width = width,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                BackColor = backColor,
                ForeColor = Color.White,
                Margin = new Padding(0, 0, 6, 6),
                Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        private void ToggleAutoScroll() {
            if (_finished) return;
            _autoScrolling = !_autoScrolling;
            _noChangeSinceUtc = DateTime.MinValue;
            _failSinceUtc = DateTime.MinValue;
            _autoScrollBtn.Text = _autoScrolling ? "暂停滚动" : "自动滚动";
            _autoScrollBtn.BackColor = _autoScrolling ? Color.FromArgb(245, 158, 11) : Color.FromArgb(30, 136, 229);
            if (_autoScrolling) {
                SendAutoWheelTick();
                _wheelTimer.Start();
            } else {
                _wheelTimer.Stop();
            }
        }

        private void OnAutoWheelTick(object sender, EventArgs e) {
            if (_finished || !_autoScrolling) {
                _wheelTimer.Stop();
                return;
            }
            SendAutoWheelTick();
        }

        private void SendAutoWheelTick() {
            // 停在选区偏左侧空白处发滚轮，减少触发居中代码/按钮悬停浮窗
            int cx = _captureRect.Left + Math.Max(8, Math.Min(24, _captureRect.Width / 6));
            int cy = _captureRect.Top + _captureRect.Height / 2;
            SetCursorPos(cx, cy);
            TriggerBurstSampling();
            mouse_event(MOUSEEVENTF_WHEEL, 0, 0, WheelNotch, UIntPtr.Zero);
        }

        private void OnCaptureTick(object sender, EventArgs e) {
            if (_finished) return;
            CaptureCurrentFrame(_autoScrolling);

            if (_previewDirty && (DateTime.Now - _lastPreviewUpdate).TotalMilliseconds >= PreviewThrottleMs) {
                UpdatePreview();
            }

            // 滚轮高频窗口结束后自动回落到 200ms 低频兜底
            if (!_autoScrolling &&
                _captureTimer.Interval != IdleSampleIntervalMs &&
                DateTime.UtcNow > _burstUntilUtc) {
                _captureTimer.Interval = IdleSampleIntervalMs;
                if (_previewDirty) {
                    UpdatePreview();
                }
            }
        }

        private void CaptureCurrentFrame(bool stopOnEnd) {
            using (Graphics g = Graphics.FromImage(_reusableFrame)) {
                g.CopyFromScreen(_captureRect.Location, Point.Empty, _captureRect.Size, CopyPixelOperation.SourceCopy);
            }

            DateTime now = DateTime.UtcNow;
            StitchStatus status = _stitcher.AddFrame(_reusableFrame);
            if (status == StitchStatus.Initialized || status == StitchStatus.Appended) {
                _noChangeSinceUtc = DateTime.MinValue;
                _failSinceUtc = DateTime.MinValue;
                _previewDirty = true;
                if (status == StitchStatus.Initialized) {
                    UpdatePreview();
                } else {
                    // 拖拽滚动条或键盘翻页触发拼接增长时，也顺带延长短暂高频窗口以防后续连续滑动
                    TriggerBurstSampling();
                }
                _statusLabel.Text = string.Format("已拼接：{0} × {1} px\r\n{2}",
                    _stitcher.Width,
                    _stitcher.TotalHeight,
                    _autoScrolling ? "自动滚动中..." : "可手动滚轮继续");
            } else if (status == StitchStatus.NoChange) {
                if (stopOnEnd) {
                    if (_noChangeSinceUtc == DateTime.MinValue) _noChangeSinceUtc = now;
                    if ((now - _noChangeSinceUtc).TotalMilliseconds >= AutoStopNoChangeMs) {
                        StopAutoScroll(string.Format("已到底部：{0} × {1} px\r\n点“完成”导出",
                            _stitcher.Width, _stitcher.TotalHeight));
                    }
                }
            } else if (status == StitchStatus.MaxHeightReached) {
                FinishCapture();
            } else if (status == StitchStatus.MatchFailed) {
                if (stopOnEnd) {
                    if (_failSinceUtc == DateTime.MinValue) _failSinceUtc = now;
                    if ((now - _failSinceUtc).TotalMilliseconds >= AutoStopFailMs) {
                        StopAutoScroll(string.Format("未检测到连续区域\r\n当前高度：{0} px", _stitcher.TotalHeight));
                    }
                }
            }
        }

        private void StopAutoScroll(string statusText) {
            _autoScrolling = false;
            _wheelTimer.Stop();
            _autoScrollBtn.Text = "自动滚动";
            _autoScrollBtn.BackColor = Color.FromArgb(30, 136, 229);
            _statusLabel.Text = statusText;
            if (_previewDirty) {
                UpdatePreview();
            }
        }

        private void UpdatePreview() {
            _previewDirty = false;
            _lastPreviewUpdate = DateTime.Now;
            int pw = Math.Max(40, _previewBox.ClientSize.Width - 2);
            int ph = Math.Max(40, _previewBox.ClientSize.Height - 2);
            Bitmap nextThumb = _stitcher.BuildPreviewThumbnail(pw, ph);
            Image old = _previewBox.Image;
            _previewBox.Image = nextThumb;
            if (old != null) old.Dispose();
        }

        private void FinishCapture() {
            if (_finished) return;
            _finished = true;
            _autoScrolling = false;
            _wheelTimer.Stop();
            _captureTimer.Stop();
            UninstallMouseHook();

            if (!_borderForm.IsDisposed) {
                _borderForm.Close();
            }

            _finalResult = _stitcher.BuildResult();
            if (_finalResult == null) {
                Close();
                return;
            }

            _statusLabel.Text = string.Format("拼接完成：{0} × {1} px\r\n请选择下一步操作",
                _finalResult.Width, _finalResult.Height);

            _autoScrollBtn.Visible = false;
            _doneBtn.Visible = false;
            _copyBtn.Visible = true;
            _pinBtn.Visible = true;
            _saveBtn.Visible = true;
            _ocrBtn.Visible = true;
            _cancelBtn.Text = "关闭";
            Height = 442;
            Activate();
        }

        private void CopyAndClose() {
            if (_finalResult != null) {
                try { Clipboard.SetImage(_finalResult); } catch { }
            }
            Close();
        }

        private void PinAndClose() {
            if (_finalResult != null && _onPin != null) {
                Bitmap copy = (Bitmap)_finalResult.Clone();
                Point loc = _captureRect.Location;
                Close();
                _onPin(copy, loc);
                return;
            }
            Close();
        }

        private void SaveAndClose() {
            if (_finalResult != null && SaveImageDialogHelper.ShowAndSave(this, _finalResult)) {
                Close();
            }
        }

        private void OcrAndClose() {
            if (_finalResult != null && _onOcr != null) {
                Bitmap copy = (Bitmap)_finalResult.Clone();
                Close();
                _onOcr(copy);
                return;
            }
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) {
                if (!_finished && _autoScrolling) {
                    ToggleAutoScroll();
                } else {
                    Close();
                }
                e.Handled = true;
            } else if (e.KeyCode == Keys.Enter) {
                if (!_finished) {
                    FinishCapture();
                } else {
                    CopyAndClose();
                }
                e.Handled = true;
            }
        }

        protected override void Dispose(bool disposing) {
            UninstallMouseHook();
            if (disposing) {
                _wheelTimer.Stop();
                _wheelTimer.Dispose();
                _captureTimer.Stop();
                _captureTimer.Dispose();
                _reusableFrame.Dispose();
                if (_borderForm != null && !_borderForm.IsDisposed) {
                    _borderForm.Close();
                    _borderForm.Dispose();
                }
                if (_previewBox.Image != null) {
                    _previewBox.Image.Dispose();
                    _previewBox.Image = null;
                }
                if (_finalResult != null) {
                    _finalResult.Dispose();
                    _finalResult = null;
                }
                _stitcher.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
