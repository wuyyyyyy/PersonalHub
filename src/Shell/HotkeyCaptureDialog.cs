using System;
using System.Drawing;
using System.Windows.Forms;
using PersonalHub.Core.Hotkeys;

namespace PersonalHub.Shell {
    internal sealed class HotkeyCaptureDialog : Form {
        private readonly HotkeyScope _scope;
        private readonly Label _previewLabel;
        private readonly Label _hintLabel;
        private readonly Button _okBtn;
        private HotkeyBinding _captured;
        private bool _pendingShiftOnly;

        public HotkeyBinding CapturedBinding {
            get { return _captured; }
        }

        public HotkeyCaptureDialog(string titleText, HotkeyBinding currentBinding, HotkeyScope scope, Icon windowIcon) {
            _scope = scope;
            Text = "修改热键";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(364, 158);
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.White;
            KeyPreview = true;
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            _captured = currentBinding;

            var caption = new Label {
                Location = new Point(18, 16),
                Size = new Size(328, 22),
                Text = "功能：" + titleText,
                ForeColor = Color.FromArgb(31, 41, 55)
            };

            _previewLabel = new Label {
                Location = new Point(18, 44),
                Size = new Size(328, 38),
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(243, 244, 246),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 136, 229),
                Text = currentBinding.ToDisplayString()
            };

            string defaultHint;
            if (_scope == HotkeyScope.Global) {
                defaultHint = "请直接按下新快捷键（组合键或 F1-F12，Esc 取消）";
            } else if (_scope == HotkeyScope.DynamicGlobal) {
                defaultHint = "支持单键（如 Esc、Space）或组合键，录完点击“确定”";
            } else {
                defaultHint = "支持单键（如 A、C、Esc、Enter、Shift）或组合键，录完点击“确定”";
            }

            _hintLabel = new Label {
                Location = new Point(18, 88),
                Size = new Size(328, 20),
                Font = new Font("Microsoft YaHei UI", 8.25f),
                ForeColor = Color.FromArgb(107, 114, 128),
                Text = defaultHint
            };

            _okBtn = new Button {
                Text = "确定",
                Location = new Point(180, 118),
                Size = new Size(78, 28),
                DialogResult = DialogResult.OK,
                TabStop = false
            };
            var cancelBtn = new Button {
                Text = "取消",
                Location = new Point(268, 118),
                Size = new Size(78, 28),
                DialogResult = DialogResult.Cancel,
                TabStop = false
            };

            Controls.Add(caption);
            Controls.Add(_previewLabel);
            Controls.Add(_hintLabel);
            Controls.Add(_okBtn);
            Controls.Add(cancelBtn);

            if (_scope == HotkeyScope.Global) {
                AcceptButton = _okBtn;
                CancelButton = cancelBtn;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData) {
            Keys keyCode = HotkeyBinding.NormalizeKey(keyData);

            // 全局热键保留 Esc 取消 / Enter 确认；局域与动态热键允许直接录制 Esc 与 Enter
            if (_scope == HotkeyScope.Global) {
                if (keyCode == Keys.Escape && (keyData & (Keys.Control | Keys.Alt | Keys.Shift)) == 0) {
                    DialogResult = DialogResult.Cancel;
                    Close();
                    return true;
                }
                if (keyCode == Keys.Enter && (keyData & (Keys.Control | Keys.Alt | Keys.Shift)) == 0) {
                    return base.ProcessCmdKey(ref msg, keyData);
                }
            }

            if (HotkeyBinding.IsModifierKey(keyCode)) {
                if (_scope == HotkeyScope.Local && keyCode == Keys.ShiftKey && (keyData & (Keys.Control | Keys.Alt)) == 0) {
                    _pendingShiftOnly = true;
                    _hintLabel.Text = "松开 Shift 绑定单键，或继续按其他键组合";
                    _hintLabel.ForeColor = Color.FromArgb(107, 114, 128);
                } else {
                    _pendingShiftOnly = false;
                }
                return true;
            }

            _pendingShiftOnly = false;

            uint mods = 0;
            if ((keyData & Keys.Control) == Keys.Control) mods |= HotkeyBinding.ModControl;
            if ((keyData & Keys.Alt) == Keys.Alt) mods |= HotkeyBinding.ModAlt;
            if ((keyData & Keys.Shift) == Keys.Shift) mods |= HotkeyBinding.ModShift;

            if (_scope == HotkeyScope.Global && mods == 0 && !HotkeyBinding.IsStandaloneGlobalAllowed(keyCode)) {
                _hintLabel.Text = "全局热键请搭配 Ctrl / Alt / Shift，或直接按 F1-F12";
                _hintLabel.ForeColor = Color.FromArgb(185, 28, 28);
                return true;
            }

            _captured = new HotkeyBinding(mods, keyCode);
            _previewLabel.Text = _captured.ToDisplayString();
            _hintLabel.Text = "点击“确定”立即生效";
            _hintLabel.ForeColor = Color.FromArgb(22, 163, 74);
            _okBtn.Enabled = true;
            return true;
        }

        protected override void OnKeyUp(KeyEventArgs e) {
            base.OnKeyUp(e);
            if (_scope == HotkeyScope.Local && _pendingShiftOnly && HotkeyBinding.NormalizeKey(e.KeyCode) == Keys.ShiftKey) {
                _pendingShiftOnly = false;
                _captured = new HotkeyBinding(0, Keys.ShiftKey);
                _previewLabel.Text = _captured.ToDisplayString();
                _hintLabel.Text = "已录制单键 Shift，点击“确定”立即生效";
                _hintLabel.ForeColor = Color.FromArgb(22, 163, 74);
                _okBtn.Enabled = true;
            }
        }
    }
}
