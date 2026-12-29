using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PersonalHub.Modules.Alerts {
    internal sealed class AlertWindow : Form {
        private readonly AlertService _alertService;
        private readonly Label _summaryLabel;
        private readonly ListView _listView;
        private readonly TextBox _detailBox;
        private readonly Button _clearSelectedBtn;
        private readonly Button _clearAllBtn;

        public AlertWindow(AlertService alertService, Icon windowIcon) {
            _alertService = alertService;

            Text = "错误提醒 - PersonalHub";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(700, 440);
            MinimumSize = new Size(520, 320);
            Font = new Font("Microsoft YaHei UI", 9f);
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            _summaryLabel = new Label {
                Dock = DockStyle.Top,
                Height = 32,
                Padding = new Padding(12, 8, 12, 4),
                Text = "当前没有错误提醒"
            };

            _listView = new ListView {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = false,
                HideSelection = false,
                MultiSelect = true
            };
            _listView.Columns.Add("时间", 145);
            _listView.Columns.Add("来源", 120);
            _listView.Columns.Add("内容", 390);
            _listView.SelectedIndexChanged += (s, e) => UpdateDetail();
            _listView.KeyDown += OnListViewKeyDown;
            _listView.Resize += (s, e) => ResizeContentColumn();

            _detailBox = new TextBox {
                Dock = DockStyle.Bottom,
                Height = 96,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(250, 250, 250)
            };

            var bottomPanel = new FlowLayoutPanel {
                Dock = DockStyle.Bottom,
                Height = 46,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8, 8, 8, 8)
            };

            var closeBtn = new Button { Text = "关闭", Width = 84, Height = 28, DialogResult = DialogResult.Cancel };
            _clearAllBtn = new Button { Text = "全部清除", Width = 92, Height = 28 };
            _clearSelectedBtn = new Button { Text = "清除选中", Width = 92, Height = 28 };

            closeBtn.Click += (s, e) => Close();
            _clearAllBtn.Click += (s, e) => _alertService.ClearAlerts();
            _clearSelectedBtn.Click += (s, e) => ClearSelected();

            bottomPanel.Controls.Add(closeBtn);
            bottomPanel.Controls.Add(_clearAllBtn);
            bottomPanel.Controls.Add(_clearSelectedBtn);
            CancelButton = closeBtn;

            var detailPanel = new Panel {
                Dock = DockStyle.Bottom,
                Height = 120,
                Padding = new Padding(12, 6, 12, 4)
            };
            var detailCaption = new Label {
                Dock = DockStyle.Top,
                Height = 20,
                Text = "详情："
            };
            detailPanel.Controls.Add(_detailBox);
            detailPanel.Controls.Add(detailCaption);

            var listPanel = new Panel {
                Dock = DockStyle.Fill,
                Padding = new Padding(12, 0, 12, 4)
            };
            listPanel.Controls.Add(_listView);

            Controls.Add(listPanel);
            Controls.Add(detailPanel);
            Controls.Add(bottomPanel);
            Controls.Add(_summaryLabel);

            _alertService.AlertsChanged += OnAlertsChanged;
            RefreshList();
            ResizeContentColumn();
        }

        private void ResizeContentColumn() {
            if (_listView.Columns.Count < 3) return;
            int remaining = _listView.ClientSize.Width - _listView.Columns[0].Width - _listView.Columns[1].Width - 4;
            if (remaining > 180) {
                _listView.Columns[2].Width = remaining;
            }
        }

        private void OnListViewKeyDown(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Delete && _listView.SelectedItems.Count > 0) {
                ClearSelected();
                e.Handled = true;
            }
        }

        private void OnAlertsChanged() {
            if (!IsDisposed) {
                RefreshList();
            }
        }

        public void RefreshList() {
            var previouslySelected = new HashSet<AlertEntry>();
            int firstSelectedIndex = -1;
            foreach (ListViewItem item in _listView.SelectedItems) {
                var entry = item.Tag as AlertEntry;
                if (entry != null) {
                    previouslySelected.Add(entry);
                }
                if (firstSelectedIndex == -1 || item.Index < firstSelectedIndex) {
                    firstSelectedIndex = item.Index;
                }
            }

            AlertEntry[] entries = _alertService.GetAlertsSnapshot();
            _listView.BeginUpdate();
            _listView.Items.Clear();
            // 最新条目显示在最上面
            for (int i = entries.Length - 1; i >= 0; i--) {
                AlertEntry entry = entries[i];
                var item = new ListViewItem(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"));
                item.SubItems.Add(entry.Source);
                item.SubItems.Add(SingleLinePreview(entry.Message));
                item.Tag = entry;
                if (previouslySelected.Contains(entry)) {
                    item.Selected = true;
                }
                _listView.Items.Add(item);
            }

            if (_listView.Items.Count > 0 && _listView.SelectedItems.Count == 0) {
                int targetIndex = 0;
                if (firstSelectedIndex >= 0) {
                    targetIndex = Math.Min(firstSelectedIndex, _listView.Items.Count - 1);
                }
                _listView.Items[targetIndex].Selected = true;
            }
            _listView.EndUpdate();

            if (entries.Length == 0) {
                _summaryLabel.Text = "当前没有错误提醒";
                _summaryLabel.ForeColor = Color.FromArgb(60, 70, 85);
            } else {
                _summaryLabel.Text = string.Format("当前共 {0} 条未读错误提醒", entries.Length);
                _summaryLabel.ForeColor = Color.FromArgb(185, 28, 28);
            }

            _clearAllBtn.Enabled = entries.Length > 0;
            UpdateDetail();
        }

        private static string SingleLinePreview(string text) {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ");
        }

        private void UpdateDetail() {
            int count = _listView.SelectedItems.Count;
            _clearSelectedBtn.Enabled = count > 0;

            if (count == 0) {
                _detailBox.Text = string.Empty;
                return;
            }
            if (count == 1) {
                var entry = _listView.SelectedItems[0].Tag as AlertEntry;
                _detailBox.Text = entry == null ? string.Empty : FormatEntry(entry);
                return;
            }
            _detailBox.Text = string.Format("已选中 {0} 条错误提醒，点击“清除选中”或按 Delete 可移除。", count);
        }

        private static string FormatEntry(AlertEntry entry) {
            return string.Format("[{0}] [{1}] {2}",
                entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                entry.Source,
                entry.Message);
        }

        private void ClearSelected() {
            if (_listView.SelectedItems.Count == 0) return;
            var toRemove = new List<AlertEntry>();
            foreach (ListViewItem item in _listView.SelectedItems) {
                var entry = item.Tag as AlertEntry;
                if (entry != null) {
                    toRemove.Add(entry);
                }
            }
            _alertService.RemoveAlerts(toRemove);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                _alertService.AlertsChanged -= OnAlertsChanged;
            }
            base.Dispose(disposing);
        }
    }
}
