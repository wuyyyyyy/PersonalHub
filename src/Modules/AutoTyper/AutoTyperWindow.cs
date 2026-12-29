using System;
using System.Drawing;
using System.Windows.Forms;
using PersonalHub.Core.Hotkeys;

namespace PersonalHub.Modules.AutoTyper {
    /// <summary>
    /// 模拟键入单例小窗（非置顶，便于用户切回目标密码框/Linux 终端时自然退至后台待命）：
    /// - 呼出时自动预填并全选剪贴板短文本（可直接用，也可直接粘贴/打字覆盖）；
    /// - 支持单行密码掩码隐藏（多行文本切换隐藏时安全保护原文本不被 Win32 ES_PASSWORD 破坏）；
    /// - 支持「输完保持」复选框（默认不勾选，输出完毕自动关闭并清空内存）。
    /// </summary>
    internal sealed class AutoTyperWindow : Form {
        private static readonly Color TextPrimary = Color.FromArgb(31, 41, 55);
        private static readonly Color TextSecondary = Color.FromArgb(107, 114, 128);
        private static readonly Color WarnAmber = Color.FromArgb(180, 83, 9);
        private static readonly Color ErrorRed = Color.FromArgb(185, 28, 28);

        private readonly int _maxChars;
        private readonly HotkeyManager _hotkeys;
        private readonly Label _hintLabel;
        private readonly Panel _editorHost;
        private readonly TextBox _multilineBox;
        private readonly TextBox _maskedSingleLineBox;
        private readonly Label _maskedMultilineBanner;
        private readonly Label _countLabel;
        private readonly CheckBox _maskCheckBox;
        private readonly CheckBox _keepOpenCheckBox;
        private readonly System.Windows.Forms.Timer _hintResetTimer;

        private string _hotkeyDisplay;
        private string _bufferText = string.Empty;
        private bool _syncingText;

        public string CurrentText {
            get { return _bufferText ?? string.Empty; }
        }

        public bool KeepOpenAfterType {
            get { return _keepOpenCheckBox != null && _keepOpenCheckBox.Checked; }
        }

        public bool IsMasked {
            get { return _maskCheckBox != null && _maskCheckBox.Checked; }
            set {
                if (_maskCheckBox != null && _maskCheckBox.Checked != value) {
                    _maskCheckBox.Checked = value;
                }
            }
        }

        public AutoTyperWindow(string hotkeyDisplay, int maxChars, HotkeyManager hotkeyManager, Icon windowIcon) {
            _hotkeyDisplay = string.IsNullOrWhiteSpace(hotkeyDisplay) ? "Ctrl + Alt + V" : hotkeyDisplay;
            _maxChars = maxChars;
            _hotkeys = hotkeyManager;

            Text = "模拟键入 - PersonalHub";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(446, 214);
            MinimumSize = new Size(360, 174);
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.White;
            KeyPreview = true;
            TopMost = false;
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            _hintLabel = new Label {
                Dock = DockStyle.Top,
                Height = 28,
                Padding = new Padding(12, 8, 12, 0),
                ForeColor = TextSecondary,
                Font = new Font("Microsoft YaHei UI", 8.5f)
            };

            _editorHost = new Panel {
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 6, 12, 6),
                BackColor = Color.White
            };

            _multilineBox = new TextBox {
                Dock = DockStyle.Fill,
                Multiline = true,
                AcceptsReturn = true,
                AcceptsTab = true,
                WordWrap = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(249, 250, 251),
                ForeColor = TextPrimary,
                Font = new Font("Consolas", 10f)
            };
            _multilineBox.TextChanged += OnMultilineTextChanged;

            // Win32 ES_PASSWORD 对 Multiline TextBox 无效，因此单行密码掩码使用独立单行控件
            _maskedSingleLineBox = new TextBox {
                Dock = DockStyle.Top,
                Multiline = false,
                UseSystemPasswordChar = true,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(249, 250, 251),
                ForeColor = TextPrimary,
                Font = new Font("Consolas", 10.5f),
                Visible = false
            };
            _maskedSingleLineBox.TextChanged += OnMaskedSingleLineTextChanged;

            _maskedMultilineBanner = new Label {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.FromArgb(243, 244, 246),
                ForeColor = TextSecondary,
                BorderStyle = BorderStyle.FixedSingle,
                Visible = false
            };

            _editorHost.Controls.Add(_multilineBox);
            _editorHost.Controls.Add(_maskedSingleLineBox);
            _editorHost.Controls.Add(_maskedMultilineBanner);

            var footer = new Panel {
                Dock = DockStyle.Bottom,
                Height = 36,
                Padding = new Padding(12, 0, 12, 6),
                BackColor = Color.White
            };

            _countLabel = new Label {
                Dock = DockStyle.Left,
                Width = 178,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = TextSecondary,
                Font = new Font("Microsoft YaHei UI", 8.5f)
            };

            var rightChecks = new FlowLayoutPanel {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0, 5, 0, 0)
            };

            _maskCheckBox = new CheckBox {
                Text = "隐藏显示",
                AutoSize = true,
                ForeColor = TextPrimary,
                Margin = new Padding(0, 0, 12, 0)
            };
            _maskCheckBox.CheckedChanged += (s, e) => RefreshMaskMode(true);

            _keepOpenCheckBox = new CheckBox {
                Text = "输完保持",
                AutoSize = true,
                ForeColor = TextPrimary,
                Margin = new Padding(0)
            };

            rightChecks.Controls.Add(_maskCheckBox);
            rightChecks.Controls.Add(_keepOpenCheckBox);
            footer.Controls.Add(rightChecks);
            footer.Controls.Add(_countLabel);

            Controls.Add(_editorHost);
            Controls.Add(footer);
            Controls.Add(_hintLabel);

            _hintResetTimer = new System.Windows.Forms.Timer();
            _hintResetTimer.Interval = 2800;
            _hintResetTimer.Tick += (s, e) => {
                _hintResetTimer.Stop();
                RestoreDefaultHint();
            };

            RestoreDefaultHint();
            UpdateCountLabel();
        }

        public void UpdateHotkeyDisplay(string hotkeyDisplay) {
            _hotkeyDisplay = string.IsNullOrWhiteSpace(hotkeyDisplay) ? "Ctrl + Alt + V" : hotkeyDisplay;
            if (!_hintResetTimer.Enabled) {
                RestoreDefaultHint();
            }
        }

        public void PrefillTextSelected(string text) {
            SetBufferText(text ?? string.Empty);
            RefreshMaskMode(false);
            FocusEditorAndSelectAll();
        }

        public void FocusEditorAndSelectAll() {
            if (_multilineBox.Visible) {
                _multilineBox.Focus();
                _multilineBox.SelectAll();
            } else if (_maskedSingleLineBox.Visible) {
                _maskedSingleLineBox.Focus();
                _maskedSingleLineBox.SelectAll();
            }
        }

        public void ShowTemporaryHint(string message, bool isError) {
            if (IsDisposed) return;
            _hintLabel.Text = message;
            _hintLabel.ForeColor = isError ? ErrorRed : WarnAmber;
            _hintResetTimer.Stop();
            _hintResetTimer.Start();
        }

        public void ClearSensitiveBuffer() {
            _bufferText = string.Empty;
            _syncingText = true;
            try {
                if (!_multilineBox.IsDisposed) _multilineBox.Text = string.Empty;
                if (!_maskedSingleLineBox.IsDisposed) _maskedSingleLineBox.Text = string.Empty;
            } finally {
                _syncingText = false;
            }
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            FocusEditorAndSelectAll();
        }

        protected override void OnDeactivate(EventArgs e) {
            base.OnDeactivate(e);
            if (_hintResetTimer.Enabled) {
                _hintResetTimer.Stop();
                RestoreDefaultHint();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
            var e = new KeyEventArgs(keyData);
            bool matchedClose = _hotkeys != null
                ? _hotkeys.Matches(AutoTyperModule.CloseHotkeyId, e)
                : (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift);
            if (matchedClose) {
                Close();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            ClearSensitiveBuffer();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                _hintResetTimer.Stop();
                _hintResetTimer.Dispose();
                ClearSensitiveBuffer();
            }
            base.Dispose(disposing);
        }

        private void RestoreDefaultHint() {
            if (IsDisposed) return;
            _hintLabel.ForeColor = TextSecondary;
            _hintLabel.Text = string.Format("输入或粘贴内容后，点击目标位置再按 {0} 输出", _hotkeyDisplay);
        }

        private void OnMultilineTextChanged(object sender, EventArgs e) {
            if (_syncingText) return;
            _bufferText = _multilineBox.Text ?? string.Empty;
            UpdateCountLabel();
        }

        private void OnMaskedSingleLineTextChanged(object sender, EventArgs e) {
            if (_syncingText) return;
            _bufferText = _maskedSingleLineBox.Text ?? string.Empty;
            UpdateCountLabel();
        }

        private void SetBufferText(string text) {
            _bufferText = text ?? string.Empty;
            _syncingText = true;
            try {
                _multilineBox.Text = _bufferText;
                if (!HasNewLine(_bufferText)) {
                    _maskedSingleLineBox.Text = _bufferText;
                } else {
                    _maskedSingleLineBox.Text = string.Empty;
                }
            } finally {
                _syncingText = false;
            }
            UpdateCountLabel();
        }

        private void RefreshMaskMode(bool focusControl) {
            bool masked = _maskCheckBox.Checked;
            bool isMulti = HasNewLine(_bufferText);

            _syncingText = true;
            try {
                if (!masked) {
                    _multilineBox.Text = _bufferText;
                    _multilineBox.Visible = true;
                    _maskedSingleLineBox.Visible = false;
                    _maskedMultilineBanner.Visible = false;
                } else if (!isMulti) {
                    _maskedSingleLineBox.Text = _bufferText;
                    _maskedSingleLineBox.Visible = true;
                    _multilineBox.Visible = false;
                    _maskedMultilineBanner.Visible = false;
                } else {
                    int lineCount = CountLines(_bufferText);
                    _maskedMultilineBanner.Text = string.Format(
                        "••••••••\r\n已隐藏多行内容（{0} 字 · {1} 行），取消勾选「隐藏显示」可编辑",
                        _bufferText.Length,
                        lineCount
                    );
                    _maskedMultilineBanner.Visible = true;
                    _multilineBox.Visible = false;
                    _maskedSingleLineBox.Visible = false;
                }
            } finally {
                _syncingText = false;
            }

            if (focusControl) {
                if (_multilineBox.Visible) {
                    _multilineBox.Focus();
                    _multilineBox.SelectionStart = _multilineBox.TextLength;
                } else if (_maskedSingleLineBox.Visible) {
                    _maskedSingleLineBox.Focus();
                    _maskedSingleLineBox.SelectionStart = _maskedSingleLineBox.TextLength;
                }
            }
        }

        private void UpdateCountLabel() {
            int len = _bufferText.Length;
            int lines = CountLines(_bufferText);
            if (len > _maxChars) {
                _countLabel.ForeColor = ErrorRed;
                _countLabel.Text = string.Format("超出上限：{0} / {1} 字", len, _maxChars);
            } else {
                _countLabel.ForeColor = TextSecondary;
                _countLabel.Text = string.Format("{0} 字 · {1} 行（上限 {2}）", len, lines, _maxChars);
            }
        }

        private static bool HasNewLine(string text) {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf('\n') >= 0 || text.IndexOf('\r') >= 0;
        }

        private static int CountLines(string text) {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = 1;
            for (int i = 0; i < text.Length; i++) {
                if (text[i] == '\n') count++;
            }
            return count;
        }
    }
}
