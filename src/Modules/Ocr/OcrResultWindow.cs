using System;
using System.Drawing;
using System.Windows.Forms;

namespace PersonalHub.Modules.Ocr {
    internal sealed class OcrResultWindow : Form {
        private readonly Label _statusLabel;
        private readonly TextBox _textBox;
        private readonly Button _copyBtn;

        public OcrResultWindow(Bitmap targetBitmap, Icon windowIcon) {
            Text = "文字识别 - PersonalHub";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(540, 360);
            MinimumSize = new Size(380, 240);
            Font = new Font("Microsoft YaHei UI", 9.5f);
            TopMost = true;
            BackColor = Color.White;
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            _statusLabel = new Label {
                Dock = DockStyle.Top,
                Height = 28,
                Padding = new Padding(12, 7, 12, 0),
                ForeColor = Color.FromArgb(107, 114, 128),
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Text = "正在识别文字..."
            };

            _textBox = new TextBox {
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(249, 250, 251),
                BorderStyle = BorderStyle.FixedSingle,
                Enabled = false
            };

            var textHost = new Panel {
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 6, 12, 6)
            };
            textHost.Controls.Add(_textBox);

            var bottom = new FlowLayoutPanel {
                Dock = DockStyle.Bottom,
                Height = 46,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(10, 8, 10, 8)
            };

            var closeBtn = new Button { Text = "关闭", Width = 84, Height = 28, DialogResult = DialogResult.Cancel };
            _copyBtn = new Button { Text = "复制全部", Width = 96, Height = 28, Enabled = false };
            closeBtn.Click += (s, e) => Close();
            _copyBtn.Click += OnCopyClick;
            bottom.Controls.Add(closeBtn);
            bottom.Controls.Add(_copyBtn);
            CancelButton = closeBtn;

            Controls.Add(textHost);
            Controls.Add(bottom);
            Controls.Add(_statusLabel);

            Bitmap copy = (Bitmap)targetBitmap.Clone();
            Shown += (s, e) => StartOcr(copy);
        }

        private void StartOcr(Bitmap copy) {
            OcrService.RecognizeAsync(copy).ContinueWith(task => {
                copy.Dispose();
                if (IsDisposed) return;
                try {
                    BeginInvoke((Action)(() => {
                        if (IsDisposed) return;
                        if (task.IsFaulted) {
                            string msg = task.Exception != null ? task.Exception.GetBaseException().Message : "未知错误";
                            _statusLabel.Text = "识别失败：" + msg;
                            _statusLabel.ForeColor = Color.FromArgb(185, 28, 28);
                            return;
                        }

                        OcrOutput output = task.Result;
                        string text = output != null ? (output.Text ?? string.Empty) : string.Empty;
                        string engineTag = (output != null && !string.IsNullOrEmpty(output.EngineName))
                            ? (" [" + output.EngineName + "]")
                            : string.Empty;
                        _textBox.Enabled = true;
                        _textBox.Text = text;

                        if (string.IsNullOrWhiteSpace(text)) {
                            _statusLabel.Text = "未识别到文字" + engineTag;
                            _copyBtn.Enabled = false;
                        } else {
                            int lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Length;
                            _statusLabel.Text = string.Format("识别完成{0}：{1} 行，{2} 字", engineTag, lines, text.Length);
                            _statusLabel.ForeColor = Color.FromArgb(22, 163, 74);
                            _copyBtn.Enabled = true;
                        }
                    }));
                } catch {
                }
            });
        }

        private void OnCopyClick(object sender, EventArgs e) {
            if (string.IsNullOrEmpty(_textBox.Text)) return;
            try {
                Clipboard.SetText(_textBox.Text);
                _copyBtn.Text = "已复制";
            } catch {
            }
        }
    }
}
