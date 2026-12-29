using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;
using PersonalHub.Core.Platform;

namespace PersonalHub.Modules.Recorder {
    internal sealed class RecordBorderForm : Form {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int BorderThickness = 2;

        private bool _paused;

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

        public RecordBorderForm(Rectangle targetScreenRect) {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            // 外扩 2px，保证录制红框完全落在录制区域之外，不会被录进画面
            Bounds = Rectangle.Inflate(targetScreenRect, BorderThickness, BorderThickness);
            BackColor = Color.Fuchsia;
            TransparencyKey = Color.Fuchsia;
        }

        public void SetPaused(bool paused) {
            if (_paused == paused) return;
            _paused = paused;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e) {
            Color c = _paused ? Color.FromArgb(245, 158, 11) : Color.FromArgb(239, 68, 68);
            using (var pen = new Pen(c, BorderThickness)) {
                e.Graphics.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
            }
        }
    }

    internal sealed class ScreenRecorderWindow : Form {
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int TargetFps = 30;

        private readonly Rectangle _captureRect;
        private readonly AppSettings _settings;
        private readonly HotkeyManager _hotkeys;
        private readonly Icon _windowIcon;
        private readonly RecordBorderForm _borderForm;
        private readonly System.Windows.Forms.Timer _uiTimer;

        private readonly Panel _dotPanel;
        private readonly Label _timeLabel;
        private readonly Label _sizeLabel;
        private readonly Button _pauseBtn;
        private readonly Button _stopBtn;
        private readonly Button _cancelBtn;

        private readonly string _tempMp4Path;
        private readonly ManualResetEventSlim _stopEvent = new ManualResetEventSlim(false);
        private readonly object _stateLock = new object();

        private Thread _workerThread;
        private volatile bool _paused;
        private volatile bool _cancelRequested;
        private volatile string _workerError;
        private long _recordedElapsedMs;
        private bool _blinkPhase;
        private bool _stopping;
        private bool _dragging;
        private Point _dragStartCursor;
        private Point _dragStartForm;
        private int _pauseTempToken;
        private int _stopTempToken;

        public bool IsRecordingActive {
            get { return !_stopping && !IsDisposed; }
        }

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle = (cp.ExStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
                return cp;
            }
        }

        public ScreenRecorderWindow(
            Rectangle rawScreenRect,
            AppSettings settings,
            HotkeyManager hotkeys,
            Icon windowIcon
        ) {
            // H.264 编码要求宽高均为不小于 16 的偶数
            int w = Math.Max(16, rawScreenRect.Width & ~1);
            int h = Math.Max(16, rawScreenRect.Height & ~1);
            _captureRect = new Rectangle(rawScreenRect.X, rawScreenRect.Y, w, h);
            _settings = settings;
            _hotkeys = hotkeys;
            _windowIcon = windowIcon;
            _tempMp4Path = Path.Combine(Path.GetTempPath(), "PersonalHub_rec_" + Guid.NewGuid().ToString("N") + ".mp4");

            Text = "录屏 - PersonalHub";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(346, 40);
            BackColor = Color.FromArgb(26, 26, 30);
            ForeColor = Color.White;
            Font = new Font("Microsoft YaHei UI", 8.75f);
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            PositionHudSafely();

            _dotPanel = new Panel {
                Location = new Point(11, 14),
                Size = new Size(12, 12),
                BackColor = Color.Transparent
            };
            _dotPanel.Paint += OnDotPaint;

            _timeLabel = new Label {
                Location = new Point(28, 10),
                Size = new Size(52, 20),
                Font = new Font("Consolas", 10.5f, FontStyle.Bold),
                ForeColor = Color.White,
                Text = "00:00"
            };

            _sizeLabel = new Label {
                Location = new Point(80, 12),
                Size = new Size(76, 18),
                Font = new Font("Consolas", 8f),
                ForeColor = Color.FromArgb(156, 163, 175),
                Text = string.Format("{0}×{1}", _captureRect.Width, _captureRect.Height)
            };

            _pauseBtn = MakeHudButton("暂停", 160, 56, Color.FromArgb(55, 65, 81));
            _stopBtn = MakeHudButton("停止", 222, 62, Color.FromArgb(239, 68, 68));
            _cancelBtn = MakeHudButton("取消", 290, 46, Color.FromArgb(63, 63, 70));

            _pauseBtn.Click += (s, e) => TogglePause();
            _stopBtn.Click += (s, e) => StopAndSave();
            _cancelBtn.Click += (s, e) => CancelAndClose();

            Controls.Add(_dotPanel);
            Controls.Add(_timeLabel);
            Controls.Add(_sizeLabel);
            Controls.Add(_pauseBtn);
            Controls.Add(_stopBtn);
            Controls.Add(_cancelBtn);

            HookDrag(_dotPanel);
            HookDrag(_timeLabel);
            HookDrag(_sizeLabel);

            _borderForm = new RecordBorderForm(_captureRect);
            _borderForm.Show();

            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 250;
            _uiTimer.Tick += OnUiTimerTick;

            if (_hotkeys != null) {
                _hotkeys.BindingsChanged += RefreshDynamicHotkeys;
            }

            Shown += (s, e) => BeginRecording();
        }

        private void PositionHudSafely() {
            Rectangle workArea = Screen.FromRectangle(_captureRect).WorkingArea;
            int x = _captureRect.Right - Width;
            if (x < workArea.Left + 6) x = Math.Max(workArea.Left + 6, _captureRect.Left);
            if (x + Width > workArea.Right - 6) x = workArea.Right - Width - 6;

            // 优先放选区正下方 8px，放不下则放正上方 8px，避免落入录屏画面内部
            int y = _captureRect.Bottom + 8;
            if (y + Height > workArea.Bottom - 4) {
                y = _captureRect.Top - Height - 8;
                if (y < workArea.Top + 4) {
                    y = Math.Max(workArea.Top + 4, workArea.Bottom - Height - 6);
                }
            }
            Location = new Point(x, y);
        }

        private static Button MakeHudButton(string text, int x, int width, Color backColor) {
            var btn = new Button {
                Text = text,
                Location = new Point(x, 6),
                Size = new Size(width, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = backColor,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderSize = 0;
            return btn;
        }

        private void HookDrag(Control ctl) {
            ctl.Cursor = Cursors.SizeAll;
            ctl.MouseDown += OnDragMouseDown;
            ctl.MouseMove += OnDragMouseMove;
            ctl.MouseUp += OnDragMouseUp;
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            OnDragMouseDown(this, e);
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            OnDragMouseMove(this, e);
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            OnDragMouseUp(this, e);
        }

        private void OnDragMouseDown(object sender, MouseEventArgs e) {
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragStartCursor = Cursor.Position;
            _dragStartForm = Location;
        }

        private void OnDragMouseMove(object sender, MouseEventArgs e) {
            if (!_dragging) return;
            Point cur = Cursor.Position;
            Location = new Point(
                _dragStartForm.X + (cur.X - _dragStartCursor.X),
                _dragStartForm.Y + (cur.Y - _dragStartCursor.Y)
            );
        }

        private void OnDragMouseUp(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) {
                _dragging = false;
            }
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            using (var pen = new Pen(Color.FromArgb(72, 72, 82), 1f)) {
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }

        private void OnDotPaint(object sender, PaintEventArgs e) {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color c;
            if (_paused) {
                c = Color.FromArgb(245, 158, 11);
            } else {
                c = _blinkPhase ? Color.FromArgb(239, 68, 68) : Color.FromArgb(153, 27, 27);
            }
            using (var br = new SolidBrush(c)) {
                e.Graphics.FillEllipse(br, 1, 1, 10, 10);
            }
        }

        private void BeginRecording() {
            RegisterDynamicHotkeys();
            _uiTimer.Start();

            _workerThread = new Thread(CaptureLoop) {
                IsBackground = true,
                Name = "PersonalHub_ScreenRecorder"
            };
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();
        }

        private void RegisterDynamicHotkeys() {
            UnregisterDynamicHotkeys();
            if (_hotkeys == null || _stopping) return;

            HotkeyBinding pauseKey = _hotkeys.GetBinding(ScreenRecorderModule.PauseHotkeyId);
            if (pauseKey.IsValid) {
                _pauseTempToken = _hotkeys.TryRegisterTemporary(pauseKey.Modifiers, pauseKey.Key, TogglePause);
            }

            HotkeyBinding stopKey = _hotkeys.GetBinding(ScreenRecorderModule.StopHotkeyId);
            if (stopKey.IsValid) {
                _stopTempToken = _hotkeys.TryRegisterTemporary(stopKey.Modifiers, stopKey.Key, StopAndSave);
            }
        }

        private void UnregisterDynamicHotkeys() {
            if (_hotkeys == null) return;
            if (_pauseTempToken > 0) {
                _hotkeys.UnregisterTemporary(_pauseTempToken);
                _pauseTempToken = 0;
            }
            if (_stopTempToken > 0) {
                _hotkeys.UnregisterTemporary(_stopTempToken);
                _stopTempToken = 0;
            }
        }

        private void RefreshDynamicHotkeys() {
            if (!_stopping && !IsDisposed) {
                RegisterDynamicHotkeys();
            }
        }

        private void OnUiTimerTick(object sender, EventArgs e) {
            if (_stopping || IsDisposed) return;

            string err = _workerError;
            if (!string.IsNullOrEmpty(err)) {
                _stopping = true;
                _uiTimer.Stop();
                UnregisterDynamicHotkeys();
                HideRecordingVisuals();
                SafeDeleteFile(_tempMp4Path);
                MessageBox.Show(this, "录屏出错：" + err, "PersonalHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }

            _blinkPhase = !_blinkPhase;
            _dotPanel.Invalidate();

            long ms = Interlocked.Read(ref _recordedElapsedMs);
            TimeSpan ts = TimeSpan.FromMilliseconds(ms);
            _timeLabel.Text = ts.TotalHours >= 1.0
                ? string.Format("{0:00}:{1:00}:{2:00}", (int)ts.TotalHours, ts.Minutes, ts.Seconds)
                : string.Format("{0:00}:{1:00}", ts.Minutes, ts.Seconds);
        }

        public void TogglePause() {
            if (_stopping || IsDisposed) return;
            _paused = !_paused;
            _pauseBtn.Text = _paused ? "继续" : "暂停";
            _pauseBtn.BackColor = _paused ? Color.FromArgb(245, 158, 11) : Color.FromArgb(55, 65, 81);
            _borderForm.SetPaused(_paused);
            _dotPanel.Invalidate();
        }

        public void StopAndSave() {
            if (_stopping || IsDisposed) return;
            _stopping = true;
            _cancelRequested = false;
            FinishRecordingFlow();
        }

        public void CancelAndClose() {
            if (_stopping || IsDisposed) return;
            _stopping = true;
            _cancelRequested = true;
            FinishRecordingFlow();
        }

        private void FinishRecordingFlow() {
            _uiTimer.Stop();
            UnregisterDynamicHotkeys();
            _pauseBtn.Enabled = false;
            _stopBtn.Enabled = false;
            _cancelBtn.Enabled = false;

            _stopEvent.Set();
            Thread worker = _workerThread;
            _workerThread = null;
            if (worker != null && worker.IsAlive) {
                worker.Join(8000);
            }

            HideRecordingVisuals();

            if (_cancelRequested) {
                SafeDeleteFile(_tempMp4Path);
                Close();
                return;
            }

            string err = _workerError;
            if (!string.IsNullOrEmpty(err)) {
                SafeDeleteFile(_tempMp4Path);
                MessageBox.Show(this, "录屏保存失败：" + err, "PersonalHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }

            if (!File.Exists(_tempMp4Path) || new FileInfo(_tempMp4Path).Length == 0) {
                SafeDeleteFile(_tempMp4Path);
                Close();
                return;
            }

            try {
                using (var dlg = new SaveFileDialog()) {
                    dlg.Title = "保存录屏";
                    dlg.Filter = "MP4 视频 (*.mp4)|*.mp4";
                    dlg.DefaultExt = "mp4";
                    dlg.FileName = "PersonalHub_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".mp4";
                    if (_settings != null && !string.IsNullOrWhiteSpace(_settings.RecordingSaveDir) &&
                        Directory.Exists(_settings.RecordingSaveDir)) {
                        dlg.InitialDirectory = _settings.RecordingSaveDir;
                    }

                    if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName)) {
                        MoveOrCopyFile(_tempMp4Path, dlg.FileName);
                        string chosenDir = Path.GetDirectoryName(dlg.FileName);
                        if (_settings != null && !string.IsNullOrWhiteSpace(chosenDir)) {
                            _settings.RecordingSaveDir = chosenDir;
                            _settings.Save();
                        }
                    } else {
                        SafeDeleteFile(_tempMp4Path);
                    }
                }
            } catch (Exception ex) {
                SafeDeleteFile(_tempMp4Path);
                MessageBox.Show("保存录屏失败：" + ex.Message, "PersonalHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            Close();
        }

        private void HideRecordingVisuals() {
            Hide();
            if (_borderForm != null && !_borderForm.IsDisposed) {
                _borderForm.Hide();
                _borderForm.Close();
            }
        }

        private void CaptureLoop() {
            const long frameIntervalHns = 10000000L / TargetFps;
            double frameIntervalMs = 1000.0 / TargetFps;

            try {
                using (var writer = new MfMp4Writer(_tempMp4Path, _captureRect.Width, _captureRect.Height, TargetFps))
                using (var frameBmp = new Bitmap(_captureRect.Width, _captureRect.Height, PixelFormat.Format32bppArgb))
                using (Graphics g = Graphics.FromImage(frameBmp)) {
                    var wallClock = Stopwatch.StartNew();
                    long pauseAccumTicks = 0;
                    long pauseStartTicks = -1;
                    double nextFrameTargetMs = 0.0;

                    while (!_stopEvent.IsSet) {
                        if (_paused) {
                            if (pauseStartTicks < 0) {
                                pauseStartTicks = wallClock.ElapsedTicks;
                            }
                            _stopEvent.Wait(25);
                            continue;
                        }

                        if (pauseStartTicks >= 0) {
                            pauseAccumTicks += (wallClock.ElapsedTicks - pauseStartTicks);
                            pauseStartTicks = -1;
                            double resumedActiveMs = (wallClock.ElapsedTicks - pauseAccumTicks) * 1000.0 / Stopwatch.Frequency;
                            nextFrameTargetMs = resumedActiveMs;
                        }

                        double activeMs = (wallClock.ElapsedTicks - pauseAccumTicks) * 1000.0 / Stopwatch.Frequency;
                        if (activeMs < nextFrameTargetMs) {
                            int sleepMs = (int)(nextFrameTargetMs - activeMs);
                            if (sleepMs >= 2) {
                                _stopEvent.Wait(sleepMs - 1);
                            } else {
                                Thread.Sleep(1);
                            }
                            continue;
                        }

                        g.CopyFromScreen(_captureRect.Location, Point.Empty, _captureRect.Size, CopyPixelOperation.SourceCopy);

                        // 录屏默认绘制真实光标，演示操作更直观
                        using (CapturedCursor cursor = CapturedCursor.Capture(_captureRect)) {
                            if (cursor != null &&
                                cursor.DrawLocation.X > -64 && cursor.DrawLocation.X < _captureRect.Width + 64 &&
                                cursor.DrawLocation.Y > -64 && cursor.DrawLocation.Y < _captureRect.Height + 64) {
                                cursor.DrawOnto(g, Point.Empty);
                            }
                        }

                        long sampleTimeHns = (long)(activeMs * 10000.0);
                        writer.WriteFrame(frameBmp, sampleTimeHns, frameIntervalHns);
                        Interlocked.Exchange(ref _recordedElapsedMs, (long)activeMs);

                        nextFrameTargetMs += frameIntervalMs;
                        // 如果编码偶发落后超过 2 帧，直接追齐当前时间，避免帧堆积突进
                        if (activeMs - nextFrameTargetMs > frameIntervalMs * 2.0) {
                            nextFrameTargetMs = activeMs + frameIntervalMs;
                        }
                    }

                    if (!_cancelRequested) {
                        writer.Finish();
                    }
                }
            } catch (Exception ex) {
                _workerError = ex.Message;
            }
        }

        private static void MoveOrCopyFile(string src, string dst) {
            if (File.Exists(dst)) {
                File.Delete(dst);
            }
            try {
                File.Move(src, dst);
            } catch {
                File.Copy(src, dst, true);
                SafeDeleteFile(src);
            }
        }

        private static void SafeDeleteFile(string path) {
            if (string.IsNullOrEmpty(path)) return;
            try {
                if (File.Exists(path)) File.Delete(path);
            } catch {
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                _stopping = true;
                _cancelRequested = true;
                _stopEvent.Set();

                if (_hotkeys != null) {
                    _hotkeys.BindingsChanged -= RefreshDynamicHotkeys;
                }
                UnregisterDynamicHotkeys();
                _uiTimer.Stop();
                _uiTimer.Dispose();

                Thread worker = _workerThread;
                _workerThread = null;
                if (worker != null && worker.IsAlive) {
                    worker.Join(3000);
                }

                if (_borderForm != null && !_borderForm.IsDisposed) {
                    _borderForm.Close();
                    _borderForm.Dispose();
                }
                _stopEvent.Dispose();
                SafeDeleteFile(_tempMp4Path);
            }
            base.Dispose(disposing);
        }
    }
}
