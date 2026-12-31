using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PersonalHub.Modules.Alerts {
    internal sealed class AlertWindow : Form {
        private static readonly Color TextPrimary = Color.FromArgb(31, 41, 55);
        private static readonly Color TextMuted = Color.FromArgb(60, 70, 85);
        private static readonly Color FilterInactiveBg = Color.FromArgb(243, 244, 246);
        private static readonly Color FilterHoverBg = Color.FromArgb(229, 231, 235);
        private static readonly Color FilterAllActiveBg = Color.FromArgb(55, 65, 81);
        private static readonly Color ErrorAccent = Color.FromArgb(220, 38, 38);
        private static readonly Color ErrorSummaryText = Color.FromArgb(185, 28, 28);
        private static readonly Color DoneAccent = Color.FromArgb(37, 99, 235);
        private static readonly Color DoneSummaryText = Color.FromArgb(29, 78, 216);

        private readonly AlertService _alertService;
        private readonly Label _summaryLabel;
        private readonly FlowLayoutPanel _filterBar;
        private readonly Button _filterAllBtn;
        private readonly Button _filterErrorBtn;
        private readonly Button _filterDoneBtn;
        private readonly ListView _listView;
        private readonly TextBox _detailBox;
        private readonly Button _clearSelectedBtn;
        private readonly Button _clearAllBtn;
        private readonly Font _kindBadgeFont;

        private AlertKind? _activeFilter;

        public AlertWindow(AlertService alertService, Icon windowIcon) {
            _alertService = alertService;

            Text = "消息提醒 - PersonalHub";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(730, 460);
            MinimumSize = new Size(540, 340);
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.White;
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            _kindBadgeFont = new Font(Font, FontStyle.Bold);

            _summaryLabel = new Label {
                Dock = DockStyle.Top,
                Height = 30,
                Padding = new Padding(12, 8, 12, 2),
                Text = "当前没有未读消息提醒",
                ForeColor = TextMuted
            };

            _filterBar = new FlowLayoutPanel {
                Dock = DockStyle.Top,
                Height = 34,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(12, 4, 12, 2),
                BackColor = Color.White
            };

            _filterAllBtn = CreateFilterButton("全部", null);
            _filterErrorBtn = CreateFilterButton("错误", AlertKind.Error);
            _filterDoneBtn = CreateFilterButton("完成", AlertKind.Done);
            _filterBar.Controls.Add(_filterAllBtn);
            _filterBar.Controls.Add(_filterErrorBtn);
            _filterBar.Controls.Add(_filterDoneBtn);

            _listView = new ListView {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = false,
                HideSelection = false,
                MultiSelect = true
            };
            _listView.Columns.Add("类型", 58);
            _listView.Columns.Add("时间", 142);
            _listView.Columns.Add("来源", 118);
            _listView.Columns.Add("内容", 370);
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
                Padding = new Padding(12, 2, 12, 4)
            };
            listPanel.Controls.Add(_listView);

            Controls.Add(listPanel);
            Controls.Add(detailPanel);
            Controls.Add(bottomPanel);
            Controls.Add(_filterBar);
            Controls.Add(_summaryLabel);

            _alertService.AlertsChanged += OnAlertsChanged;
            RefreshList();
            ResizeContentColumn();
        }

        private Button CreateFilterButton(string text, AlertKind? filter) {
            var btn = new Button {
                Text = text,
                Height = 26,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(64, 26),
                Padding = new Padding(10, 0, 10, 0),
                Margin = new Padding(0, 0, 8, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (s, e) => SetFilter(filter);
            return btn;
        }

        public void SetFilter(AlertKind? filter) {
            if (_activeFilter == filter) return;
            _activeFilter = filter;
            RefreshList();
        }

        private void UpdateFilterButtons(int totalCount, int errorCount, int doneCount) {
            _filterAllBtn.Text = totalCount > 0 ? string.Format("全部 ({0})", totalCount) : "全部";
            _filterErrorBtn.Text = errorCount > 0 ? string.Format("错误 ({0})", errorCount) : "错误";
            _filterDoneBtn.Text = doneCount > 0 ? string.Format("完成 ({0})", doneCount) : "完成";

            ApplyFilterStyle(_filterAllBtn, !_activeFilter.HasValue, FilterAllActiveBg);
            ApplyFilterStyle(_filterErrorBtn, _activeFilter == AlertKind.Error, ErrorAccent);
            ApplyFilterStyle(_filterDoneBtn, _activeFilter == AlertKind.Done, DoneAccent);
        }

        private static void ApplyFilterStyle(Button btn, bool active, Color activeBg) {
            btn.BackColor = active ? activeBg : FilterInactiveBg;
            btn.ForeColor = active ? Color.White : TextPrimary;
            btn.FlatAppearance.MouseOverBackColor = active ? activeBg : FilterHoverBg;
        }

        private void ResizeContentColumn() {
            if (_listView.Columns.Count < 4) return;
            int remaining = _listView.ClientSize.Width
                - _listView.Columns[0].Width
                - _listView.Columns[1].Width
                - _listView.Columns[2].Width - 4;
            if (remaining > 160) {
                _listView.Columns[3].Width = remaining;
            }
        }

        private void OnListViewKeyDown(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Delete && _listView.SelectedItems.Count > 0) {
                ClearSelected();
                e.Handled = true;
            } else if (e.Control && e.KeyCode == Keys.A && _listView.Items.Count > 0) {
                _listView.BeginUpdate();
                foreach (ListViewItem item in _listView.Items) {
                    item.Selected = true;
                }
                _listView.EndUpdate();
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
            int errorCount = 0;
            int doneCount = 0;
            for (int i = 0; i < entries.Length; i++) {
                if (entries[i].Kind == AlertKind.Error) {
                    errorCount++;
                } else {
                    doneCount++;
                }
            }

            UpdateFilterButtons(entries.Length, errorCount, doneCount);

            _listView.BeginUpdate();
            _listView.Items.Clear();
            // 最新条目显示在最上面
            for (int i = entries.Length - 1; i >= 0; i--) {
                AlertEntry entry = entries[i];
                if (_activeFilter.HasValue && entry.Kind != _activeFilter.Value) {
                    continue;
                }

                string kindText = GetKindLabel(entry.Kind);
                var item = new ListViewItem(kindText);
                item.UseItemStyleForSubItems = false;
                item.ForeColor = entry.Kind == AlertKind.Error ? ErrorAccent : DoneAccent;
                item.Font = _kindBadgeFont;

                item.SubItems.Add(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"));
                item.SubItems.Add(entry.Source);
                item.SubItems.Add(SingleLinePreview(entry.Message));
                for (int s = 1; s < item.SubItems.Count; s++) {
                    item.SubItems[s].ForeColor = TextPrimary;
                    item.SubItems[s].Font = Font;
                }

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
                _summaryLabel.Text = "当前没有未读消息提醒";
                _summaryLabel.ForeColor = TextMuted;
            } else if (errorCount > 0 && doneCount > 0) {
                _summaryLabel.Text = string.Format("当前共 {0} 条未读提醒（错误 {1}，完成 {2}）", entries.Length, errorCount, doneCount);
                _summaryLabel.ForeColor = ErrorSummaryText;
            } else if (errorCount > 0) {
                _summaryLabel.Text = string.Format("当前共 {0} 条未读错误提醒", errorCount);
                _summaryLabel.ForeColor = ErrorSummaryText;
            } else {
                _summaryLabel.Text = string.Format("当前共 {0} 条未读完成提示", doneCount);
                _summaryLabel.ForeColor = DoneSummaryText;
            }

            _clearAllBtn.Enabled = entries.Length > 0;
            UpdateDetail();
        }

        private static string GetKindLabel(AlertKind kind) {
            return kind == AlertKind.Error ? "错误" : "完成";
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
            _detailBox.Text = string.Format("已选中 {0} 条消息提醒，点击“清除选中”或按 Delete 可移除。", count);
        }

        private static string FormatEntry(AlertEntry entry) {
            return string.Format("[{0}] [{1}] [{2}] {3}",
                GetKindLabel(entry.Kind),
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
                if (_kindBadgeFont != null) {
                    _kindBadgeFont.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }
}
