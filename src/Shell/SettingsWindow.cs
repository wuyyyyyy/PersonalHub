using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;
using PersonalHub.Core.Platform;

namespace PersonalHub.Shell {
    internal sealed class SettingsWindow : Form {
        private static readonly Color SidebarBg = Color.FromArgb(243, 244, 246);
        private static readonly Color SidebarDivider = Color.FromArgb(229, 231, 235);
        private static readonly Color ActiveGreen = Color.FromArgb(34, 197, 94);
        private static readonly Color TextPrimary = Color.FromArgb(31, 41, 55);
        private static readonly Color TextSecondary = Color.FromArgb(107, 114, 128);

        private readonly bool _isAdmin;
        private readonly HotkeyManager _hotkeyManager;
        private readonly List<HotkeyEntry> _fixedHotkeys;
        private readonly Action _openQuickEntry;
        private readonly Action _restartAsAdmin;
        private readonly Action _rebuildIconCache;
        private readonly Func<string> _getQuickEntryDir;
        private readonly Action<string> _setQuickEntryDir;
        private readonly Func<int> _getDelaySeconds;
        private readonly Action<int> _setDelaySeconds;
        private readonly Func<bool> _getCaptureCursor;
        private readonly Action<bool> _setCaptureCursor;
        private readonly Func<OcrEngineMode> _getOcrEngineMode;
        private readonly Action<OcrEngineMode> _setOcrEngineMode;
        private readonly Func<bool> _getHttpNotifyEnabled;
        private readonly Func<int> _getHttpNotifyPort;
        private readonly Func<bool, int, bool> _applyHttpNotify;
        private readonly Func<string> _getHttpNotifyStatus;
        private readonly Func<bool> _getHttpNotifyListening;
        private readonly Icon _windowIcon;

        private readonly Button[] _navButtons;
        private readonly Panel[] _pages;
        private readonly CheckBox _autoStartCheckBox;
        private readonly CheckBox _captureCursorCheckBox;
        private readonly ComboBox _ocrEngineCombo;
        private readonly TextBox _quickEntryTextBox;
        private readonly NumericUpDown _delaySecondsInput;
        private readonly CheckBox _httpNotifyCheckBox;
        private readonly NumericUpDown _httpPortInput;
        private readonly Label _httpStatusLabel;
        private readonly Label _moduleStatusLabel;
        private readonly FlowLayoutPanel _hotkeyFilterBar;
        private readonly ListView _hotkeyList;
        private readonly Button _editHotkeyBtn;
        private readonly Button _resetHotkeyBtn;

        private readonly List<Button> _filterButtons = new List<Button>();
        private string _activeHotkeyCategory; // null 表示“全部”
        private bool _updatingControls;

        public SettingsWindow(
            bool isAdmin,
            string moduleStatus,
            HotkeyManager hotkeyManager,
            IEnumerable<HotkeyEntry> fixedHotkeys,
            Action openQuickEntry,
            Action restartAsAdmin,
            Action rebuildIconCache,
            Func<string> getQuickEntryDir,
            Action<string> setQuickEntryDir,
            Func<int> getDelaySeconds,
            Action<int> setDelaySeconds,
            Func<bool> getCaptureCursor,
            Action<bool> setCaptureCursor,
            Func<OcrEngineMode> getOcrEngineMode,
            Action<OcrEngineMode> setOcrEngineMode,
            Func<bool> getHttpNotifyEnabled,
            Func<int> getHttpNotifyPort,
            Func<bool, int, bool> applyHttpNotify,
            Func<string> getHttpNotifyStatus,
            Func<bool> getHttpNotifyListening,
            Icon windowIcon
        ) {
            _isAdmin = isAdmin;
            _hotkeyManager = hotkeyManager;
            _fixedHotkeys = fixedHotkeys != null ? new List<HotkeyEntry>(fixedHotkeys) : new List<HotkeyEntry>();
            _openQuickEntry = openQuickEntry;
            _restartAsAdmin = restartAsAdmin;
            _rebuildIconCache = rebuildIconCache;
            _getQuickEntryDir = getQuickEntryDir;
            _setQuickEntryDir = setQuickEntryDir;
            _getDelaySeconds = getDelaySeconds;
            _setDelaySeconds = setDelaySeconds;
            _getCaptureCursor = getCaptureCursor;
            _setCaptureCursor = setCaptureCursor;
            _getOcrEngineMode = getOcrEngineMode;
            _setOcrEngineMode = setOcrEngineMode;
            _getHttpNotifyEnabled = getHttpNotifyEnabled;
            _getHttpNotifyPort = getHttpNotifyPort;
            _applyHttpNotify = applyHttpNotify;
            _getHttpNotifyStatus = getHttpNotifyStatus;
            _getHttpNotifyListening = getHttpNotifyListening;
            _windowIcon = windowIcon;

            Text = "设置 - PersonalHub";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(690, 485);
            MinimumSize = new Size(610, 420);
            Font = new Font("Microsoft YaHei UI", 9f);
            BackColor = Color.White;
            KeyPreview = true;
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            var sidebar = new Panel {
                Dock = DockStyle.Left,
                Width = 120,
                BackColor = SidebarBg,
                Padding = new Padding(0, 10, 0, 10)
            };
            sidebar.Controls.Add(new Panel {
                Dock = DockStyle.Right,
                Width = 1,
                BackColor = SidebarDivider
            });

            string[] navNames = new[] { "通用", "快捷键" };
            _navButtons = new Button[navNames.Length];
            for (int i = navNames.Length - 1; i >= 0; i--) {
                int idx = i;
                var btn = new Button {
                    Dock = DockStyle.Top,
                    Height = 36,
                    FlatStyle = FlatStyle.Flat,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(18, 0, 0, 0),
                    Text = navNames[i],
                    Cursor = Cursors.Hand,
                    TabStop = false
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.Click += (s, e) => SwitchPage(idx);
                _navButtons[i] = btn;
                sidebar.Controls.Add(btn);
            }

            var contentHost = new Panel {
                Dock = DockStyle.Fill,
                BackColor = Color.White,
                Padding = new Padding(22, 18, 22, 18)
            };

            Panel generalPage = BuildGeneralPage(
                out _autoStartCheckBox,
                out _captureCursorCheckBox,
                out _ocrEngineCombo,
                out _quickEntryTextBox,
                out _delaySecondsInput,
                out _httpNotifyCheckBox,
                out _httpPortInput,
                out _httpStatusLabel
            );
            Panel hotkeysPage = BuildHotkeysPage(
                moduleStatus,
                out _moduleStatusLabel,
                out _hotkeyFilterBar,
                out _hotkeyList,
                out _editHotkeyBtn,
                out _resetHotkeyBtn
            );
            _pages = new[] { generalPage, hotkeysPage };

            for (int i = 0; i < _pages.Length; i++) {
                _pages[i].Dock = DockStyle.Fill;
                _pages[i].Visible = false;
                contentHost.Controls.Add(_pages[i]);
            }

            Controls.Add(contentHost);
            Controls.Add(sidebar);

            if (_hotkeyManager != null) {
                _hotkeyManager.BindingsChanged += OnBindingsChanged;
            }

            RefreshAllGeneralStates();
            RebuildHotkeyFilterBar();
            RefreshHotkeyList();
            SwitchPage(0);
        }

        private Panel BuildGeneralPage(
            out CheckBox autoStartCheckBox,
            out CheckBox captureCursorCheckBox,
            out ComboBox ocrEngineCombo,
            out TextBox quickEntryTextBox,
            out NumericUpDown delaySecondsInput,
            out CheckBox httpNotifyCheckBox,
            out NumericUpDown httpPortInput,
            out Label httpStatusLabel
        ) {
            var page = new Panel { BackColor = Color.White };

            var title = new Label {
                Dock = DockStyle.Top,
                Height = 32,
                Text = "通用",
                Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                ForeColor = TextPrimary
            };

            autoStartCheckBox = new CheckBox {
                Dock = DockStyle.Top,
                Height = 30,
                Text = "开机时自动启动",
                ForeColor = TextPrimary
            };
            autoStartCheckBox.CheckedChanged += OnAutoStartCheckedChanged;

            captureCursorCheckBox = new CheckBox {
                Dock = DockStyle.Top,
                Height = 30,
                Text = "捕捉鼠标指针",
                ForeColor = TextPrimary
            };
            captureCursorCheckBox.CheckedChanged += (s, e) => {
                if (!_updatingControls && _setCaptureCursor != null) {
                    _setCaptureCursor(_captureCursorCheckBox.Checked);
                }
            };

            // OCR 引擎选择（默认自动优先本机微信 OCR，失败/未安装时依次回退 RapidOCR 与 Windows OCR）
            var ocrRow = new Panel {
                Dock = DockStyle.Top,
                Height = 34,
                Padding = new Padding(0, 4, 0, 2)
            };
            var ocrLabel = new Label {
                Location = new Point(0, 8),
                Size = new Size(96, 22),
                Text = "OCR 引擎：",
                ForeColor = TextPrimary
            };
            ocrEngineCombo = new ComboBox {
                Location = new Point(98, 4),
                Size = new Size(168, 24),
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            ocrEngineCombo.Items.AddRange(new object[] {
                "自动（优先微信）",
                "微信 OCR",
                "RapidOCR",
                "Windows OCR"
            });
            ocrEngineCombo.SelectedIndexChanged += (s, e) => {
                if (!_updatingControls && _setOcrEngineMode != null) {
                    int idx = _ocrEngineCombo.SelectedIndex;
                    if (idx < 0 || idx > 3) idx = 0;
                    _setOcrEngineMode((OcrEngineMode)idx);
                }
            };
            ocrRow.Controls.Add(ocrLabel);
            ocrRow.Controls.Add(ocrEngineCombo);

            // 延时截图默认倒计时秒数（用户输入）
            var delayRow = new Panel {
                Dock = DockStyle.Top,
                Height = 34,
                Padding = new Padding(0, 4, 0, 2)
            };
            var delayLabel = new Label {
                Location = new Point(0, 8),
                Size = new Size(96, 22),
                Text = "延时截图秒数：",
                ForeColor = TextPrimary
            };
            delaySecondsInput = new NumericUpDown {
                Location = new Point(98, 5),
                Size = new Size(68, 24),
                Minimum = AppSettings.MinDelaySeconds,
                Maximum = AppSettings.MaxDelaySeconds,
                Value = 3
            };
            delaySecondsInput.ValueChanged += (s, e) => {
                if (!_updatingControls && _setDelaySeconds != null) {
                    _setDelaySeconds((int)_delaySecondsInput.Value);
                }
            };
            var delayUnit = new Label {
                Location = new Point(172, 8),
                AutoSize = true,
                Text = "秒",
                ForeColor = TextSecondary
            };
            delayRow.Controls.Add(delayLabel);
            delayRow.Controls.Add(delaySecondsInput);
            delayRow.Controls.Add(delayUnit);

            // 快速入口文件夹选择（方便在不同电脑/借给朋友时自选目录）
            var quickRow = new TableLayoutPanel {
                Dock = DockStyle.Top,
                Height = 36,
                ColumnCount = 3,
                RowCount = 1,
                Padding = new Padding(0, 4, 0, 4),
                Margin = new Padding(0)
            };
            quickRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98f));
            quickRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            quickRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
            quickRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var quickLabel = new Label {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "快速入口目录：",
                ForeColor = TextPrimary,
                Margin = new Padding(0)
            };
            quickEntryTextBox = new TextBox {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(249, 250, 251),
                ForeColor = TextPrimary,
                Margin = new Padding(0, 2, 8, 2)
            };
            var browseBtn = new Button {
                Dock = DockStyle.Fill,
                Text = "选择...",
                Margin = new Padding(0, 1, 0, 1)
            };
            browseBtn.Click += OnBrowseQuickEntryClick;

            quickRow.Controls.Add(quickLabel, 0, 0);
            quickRow.Controls.Add(quickEntryTextBox, 1, 0);
            quickRow.Controls.Add(browseBtn, 2, 0);

            // 本机 HTTP 通知接口（仅监听 127.0.0.1，默认关闭并持久化）
            var httpRow = new Panel {
                Dock = DockStyle.Top,
                Height = 34,
                Padding = new Padding(0, 4, 0, 2)
            };
            httpNotifyCheckBox = new CheckBox {
                Location = new Point(0, 6),
                AutoSize = true,
                Text = "本机 HTTP 通知",
                ForeColor = TextPrimary
            };
            var httpPortLabel = new Label {
                Location = new Point(132, 8),
                AutoSize = true,
                Text = "端口：",
                ForeColor = TextPrimary
            };
            httpPortInput = new NumericUpDown {
                Location = new Point(174, 5),
                Size = new Size(74, 24),
                Minimum = AppSettings.MinHttpNotifyPort,
                Maximum = AppSettings.MaxHttpNotifyPort,
                Value = AppSettings.DefaultHttpNotifyPort
            };
            httpStatusLabel = new Label {
                Location = new Point(258, 8),
                AutoSize = true,
                ForeColor = TextSecondary,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Text = string.Empty
            };
            httpNotifyCheckBox.CheckedChanged += OnHttpNotifySettingChanged;
            httpPortInput.ValueChanged += OnHttpNotifySettingChanged;
            httpRow.Controls.Add(httpNotifyCheckBox);
            httpRow.Controls.Add(httpPortLabel);
            httpRow.Controls.Add(httpPortInput);
            httpRow.Controls.Add(httpStatusLabel);

            var dividerHost = new Panel {
                Dock = DockStyle.Top,
                Height = 20,
                Padding = new Padding(0, 8, 0, 11)
            };
            dividerHost.Controls.Add(new Panel {
                Dock = DockStyle.Fill,
                BackColor = SidebarDivider
            });

            var buttonFlow = new FlowLayoutPanel {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight,
                Padding = new Padding(0, 4, 0, 0)
            };

            var adminBtn = CreateActionButton("提权管理员", !_isAdmin, () => {
                if (_restartAsAdmin != null) _restartAsAdmin();
            });
            var quickBtn = CreateActionButton("打开快速入口", true, () => {
                if (_openQuickEntry != null) _openQuickEntry();
            });
            var cacheBtn = CreateActionButton("重建图标缓存", true, () => {
                if (_rebuildIconCache != null) _rebuildIconCache();
            });

            buttonFlow.Controls.Add(adminBtn);
            buttonFlow.Controls.Add(quickBtn);
            buttonFlow.Controls.Add(cacheBtn);

            page.Controls.Add(buttonFlow);
            page.Controls.Add(dividerHost);
            page.Controls.Add(httpRow);
            page.Controls.Add(quickRow);
            page.Controls.Add(delayRow);
            page.Controls.Add(ocrRow);
            page.Controls.Add(captureCursorCheckBox);
            page.Controls.Add(autoStartCheckBox);
            page.Controls.Add(title);
            return page;
        }

        private void OnBrowseQuickEntryClick(object sender, EventArgs e) {
            using (var dlg = new FolderBrowserDialog()) {
                dlg.Description = "选择快速入口文件夹";
                dlg.ShowNewFolderButton = true;
                string current = _getQuickEntryDir != null ? _getQuickEntryDir() : string.Empty;
                if (!string.IsNullOrEmpty(current) && Directory.Exists(current)) {
                    dlg.SelectedPath = current;
                }
                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath)) {
                    if (_setQuickEntryDir != null) {
                        _setQuickEntryDir(dlg.SelectedPath);
                    }
                    RefreshQuickEntryDirState();
                }
            }
        }

        private static Button CreateActionButton(string text, bool enabled, Action onClick) {
            var btn = new Button {
                Text = text,
                Width = 112,
                Height = 32,
                Margin = new Padding(0, 0, 10, 8),
                Enabled = enabled
            };
            btn.Click += (s, e) => {
                if (onClick != null) onClick();
            };
            return btn;
        }

        private Panel BuildHotkeysPage(
            string moduleStatus,
            out Label statusLabel,
            out FlowLayoutPanel filterBar,
            out ListView listView,
            out Button editBtn,
            out Button resetBtn
        ) {
            var page = new Panel { BackColor = Color.White };

            var title = new Label {
                Dock = DockStyle.Top,
                Height = 28,
                Text = "快捷键",
                Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
                ForeColor = TextPrimary
            };

            statusLabel = new Label {
                Dock = DockStyle.Top,
                Height = 22,
                ForeColor = TextSecondary,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Text = string.Format("当前状态：{0}  |  双击可修改项直接热切换", moduleStatus)
            };

            filterBar = new FlowLayoutPanel {
                Dock = DockStyle.Top,
                Height = 34,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 4, 0, 2)
            };

            listView = new ListView {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = false,
                HideSelection = false,
                MultiSelect = false
            };
            listView.Columns.Add("模块", 64);
            listView.Columns.Add("快捷键 / 操作", 192);
            listView.Columns.Add("说明", 140);
            listView.Columns.Add("状态", 62);
            listView.Resize += (s, e) => ResizeHotkeyColumn();
            listView.SelectedIndexChanged += (s, e) => UpdateHotkeyButtons();
            listView.DoubleClick += (s, e) => EditSelectedHotkey();

            var listHost = new Panel {
                Dock = DockStyle.Fill,
                Padding = new Padding(0, 4, 0, 6)
            };
            listHost.Controls.Add(listView);

            var bottom = new FlowLayoutPanel {
                Dock = DockStyle.Bottom,
                Height = 36,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 4, 0, 0)
            };
            resetBtn = new Button { Text = "恢复默认", Width = 86, Height = 28, Enabled = false };
            editBtn = new Button { Text = "修改热键", Width = 86, Height = 28, Enabled = false, Margin = new Padding(0, 0, 8, 0) };
            resetBtn.Click += (s, e) => ResetSelectedHotkey();
            editBtn.Click += (s, e) => EditSelectedHotkey();
            bottom.Controls.Add(resetBtn);
            bottom.Controls.Add(editBtn);

            page.Controls.Add(listHost);
            page.Controls.Add(bottom);
            page.Controls.Add(filterBar);
            page.Controls.Add(statusLabel);
            page.Controls.Add(title);
            return page;
        }

        private void RebuildHotkeyFilterBar() {
            if (_hotkeyFilterBar == null || IsDisposed) return;

            var categories = new List<string>();
            if (_hotkeyManager != null) {
                HotkeyInfo[] infos = _hotkeyManager.GetAllInfos();
                for (int i = 0; i < infos.Length; i++) {
                    AddUniqueCategory(categories, infos[i].Category);
                }
            }
            for (int i = 0; i < _fixedHotkeys.Count; i++) {
                AddUniqueCategory(categories, _fixedHotkeys[i].Category);
            }
            categories.Sort((a, b) => {
                int oa = GetCategoryOrder(a);
                int ob = GetCategoryOrder(b);
                if (oa != ob) return oa.CompareTo(ob);
                return string.Compare(a, b, StringComparison.Ordinal);
            });

            _hotkeyFilterBar.SuspendLayout();
            _hotkeyFilterBar.Controls.Clear();
            _filterButtons.Clear();

            AddFilterButton("全部", null);
            for (int i = 0; i < categories.Count; i++) {
                AddFilterButton(categories[i], categories[i]);
            }

            UpdateFilterButtonStyles();
            _hotkeyFilterBar.ResumeLayout();
        }

        private static void AddUniqueCategory(List<string> list, string category) {
            if (string.IsNullOrWhiteSpace(category)) return;
            for (int i = 0; i < list.Count; i++) {
                if (string.Equals(list[i], category, StringComparison.Ordinal)) return;
            }
            list.Add(category);
        }

        private void AddFilterButton(string label, string categoryKey) {
            var btn = new Button {
                Text = label,
                Tag = categoryKey,
                Height = 26,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(56, 26),
                Padding = new Padding(10, 0, 10, 0),
                Margin = new Padding(0, 0, 6, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (s, e) => SelectHotkeyCategory(categoryKey);
            _filterButtons.Add(btn);
            _hotkeyFilterBar.Controls.Add(btn);
        }

        public void SelectHotkeyCategory(string categoryKey) {
            _activeHotkeyCategory = categoryKey;
            UpdateFilterButtonStyles();
            RefreshHotkeyList();
        }

        private void UpdateFilterButtonStyles() {
            for (int i = 0; i < _filterButtons.Count; i++) {
                Button btn = _filterButtons[i];
                string key = btn.Tag as string;
                bool active = string.Equals(key, _activeHotkeyCategory, StringComparison.Ordinal);
                btn.BackColor = active ? ActiveGreen : SidebarBg;
                btn.ForeColor = active ? Color.White : TextPrimary;
                btn.FlatAppearance.MouseOverBackColor = active ? ActiveGreen : Color.FromArgb(229, 231, 235);
            }
        }

        private void ResizeHotkeyColumn() {
            if (_hotkeyList == null || _hotkeyList.Columns.Count < 4) return;
            int remaining = _hotkeyList.ClientSize.Width
                - _hotkeyList.Columns[0].Width
                - _hotkeyList.Columns[1].Width
                - _hotkeyList.Columns[3].Width - 4;
            if (remaining > 72) {
                _hotkeyList.Columns[2].Width = remaining;
            }
        }

        private void OnBindingsChanged() {
            if (!IsDisposed) {
                RefreshHotkeyList();
            }
        }

        private sealed class HotkeyRowData {
            public string Category;
            public string Combo;
            public string Description;
            public string Status;
            public string HotkeyId;
            public bool IsFixed;
            public bool IsRegistered;
            public int OriginalIndex;
        }

        private static int GetCategoryOrder(string category) {
            if (category == "截图") return 0;
            if (category == "贴图") return 1;
            if (category == "录屏") return 2;
            if (category == "连点器") return 3;
            if (category == "模拟键入") return 4;
            return 100;
        }

        public void RefreshHotkeyList() {
            if (_hotkeyList == null || IsDisposed) return;

            string selectedId = GetSelectedHotkeyId();
            var rows = new List<HotkeyRowData>();
            int seq = 0;

            if (_hotkeyManager != null) {
                HotkeyInfo[] infos = _hotkeyManager.GetAllInfos();
                for (int i = 0; i < infos.Length; i++) {
                    HotkeyInfo info = infos[i];
                    if (_activeHotkeyCategory != null &&
                        !string.Equals(info.Category, _activeHotkeyCategory, StringComparison.Ordinal)) {
                        continue;
                    }
                    rows.Add(new HotkeyRowData {
                        Category = info.Category,
                        Combo = info.CurrentBinding.ToDisplayString(),
                        Description = info.Description,
                        Status = info.IsRegistered ? "已生效" : "被占用",
                        HotkeyId = info.Id,
                        IsFixed = false,
                        IsRegistered = info.IsRegistered,
                        OriginalIndex = seq++
                    });
                }
            }

            for (int i = 0; i < _fixedHotkeys.Count; i++) {
                HotkeyEntry entry = _fixedHotkeys[i];
                if (_activeHotkeyCategory != null &&
                    !string.Equals(entry.Category, _activeHotkeyCategory, StringComparison.Ordinal)) {
                    continue;
                }
                rows.Add(new HotkeyRowData {
                    Category = entry.Category,
                    Combo = entry.Combo,
                    Description = entry.Description,
                    Status = "固定",
                    HotkeyId = null,
                    IsFixed = true,
                    IsRegistered = true,
                    OriginalIndex = seq++
                });
            }

            // 优先按模块分组排序（截图 -> 贴图 -> 连点器），模块内可热切换项排在固定项前面
            rows.Sort((a, b) => {
                int ordA = GetCategoryOrder(a.Category);
                int ordB = GetCategoryOrder(b.Category);
                if (ordA != ordB) return ordA.CompareTo(ordB);
                int nameCmp = string.Compare(a.Category, b.Category, StringComparison.Ordinal);
                if (nameCmp != 0) return nameCmp;
                if (a.IsFixed != b.IsFixed) return a.IsFixed ? 1 : -1;
                return a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            _hotkeyList.BeginUpdate();
            _hotkeyList.Items.Clear();

            for (int i = 0; i < rows.Count; i++) {
                HotkeyRowData r = rows[i];
                var item = new ListViewItem(r.Category);
                item.SubItems.Add(r.Combo);
                item.SubItems.Add(r.Description);
                item.SubItems.Add(r.Status);
                if (!r.IsFixed) {
                    item.Tag = r.HotkeyId;
                    if (!r.IsRegistered) {
                        item.ForeColor = Color.FromArgb(185, 28, 28);
                    }
                    if (!string.IsNullOrEmpty(selectedId) && string.Equals(selectedId, r.HotkeyId, StringComparison.OrdinalIgnoreCase)) {
                        item.Selected = true;
                    }
                } else {
                    item.ForeColor = TextSecondary;
                }
                _hotkeyList.Items.Add(item);
            }

            _hotkeyList.EndUpdate();
            UpdateHotkeyButtons();
        }

        private string GetSelectedHotkeyId() {
            if (_hotkeyList == null || _hotkeyList.SelectedItems.Count == 0) return null;
            return _hotkeyList.SelectedItems[0].Tag as string;
        }

        private void UpdateHotkeyButtons() {
            string id = GetSelectedHotkeyId();
            bool editable = !string.IsNullOrEmpty(id) && _hotkeyManager != null;
            _editHotkeyBtn.Enabled = editable;
            if (editable) {
                HotkeyInfo info = _hotkeyManager.GetInfo(id);
                _resetHotkeyBtn.Enabled = info != null && (!info.CurrentBinding.Equals(info.DefaultBinding) || !info.IsRegistered);
            } else {
                _resetHotkeyBtn.Enabled = false;
            }
        }

        private void EditSelectedHotkey() {
            string id = GetSelectedHotkeyId();
            if (string.IsNullOrEmpty(id) || _hotkeyManager == null) return;

            HotkeyInfo info = _hotkeyManager.GetInfo(id);
            if (info == null) return;

            HotkeyBinding chosen = default(HotkeyBinding);
            DialogResult result;

            // 录制期间暂时释放全局热键，避免按到当前热键时误触发功能
            _hotkeyManager.Suspend();
            try {
                using (var dlg = new HotkeyCaptureDialog(info.Category + " - " + info.Description, info.CurrentBinding, info.Scope, _windowIcon)) {
                    result = dlg.ShowDialog(this);
                    if (result == DialogResult.OK) {
                        chosen = dlg.CapturedBinding;
                    }
                }
            } finally {
                _hotkeyManager.Resume();
            }

            if (result != DialogResult.OK) return;

            string error;
            if (!_hotkeyManager.TryRebind(id, chosen, out error)) {
                MessageBox.Show(this, error, "PersonalHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ResetSelectedHotkey() {
            string id = GetSelectedHotkeyId();
            if (string.IsNullOrEmpty(id) || _hotkeyManager == null) return;

            string error;
            if (!_hotkeyManager.ResetToDefault(id, out error)) {
                MessageBox.Show(this, error, "PersonalHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void SwitchPage(int index) {
            for (int i = 0; i < _pages.Length; i++) {
                bool active = (i == index);
                _pages[i].Visible = active;
                _navButtons[i].BackColor = active ? ActiveGreen : SidebarBg;
                _navButtons[i].ForeColor = active ? Color.White : TextPrimary;
                _navButtons[i].FlatAppearance.MouseOverBackColor = active ? ActiveGreen : Color.FromArgb(230, 233, 238);
            }
            if (index == 1) {
                ResizeHotkeyColumn();
            }
        }

        public void UpdateModuleStatus(string moduleStatus) {
            if (_moduleStatusLabel != null && !IsDisposed) {
                _moduleStatusLabel.Text = string.Format("当前状态：{0}  |  双击可修改项直接热切换", moduleStatus);
            }
        }

        public void RefreshAllGeneralStates() {
            RefreshAutoStartState();
            RefreshCaptureCursorState();
            RefreshOcrEngineState();
            RefreshQuickEntryDirState();
            RefreshDelaySecondsState();
            RefreshHttpNotifyState();
        }

        public void RefreshAutoStartState() {
            if (_autoStartCheckBox == null || IsDisposed) return;
            _updatingControls = true;
            try {
                _autoStartCheckBox.Checked = AutoStartHelper.IsEnabled();
            } finally {
                _updatingControls = false;
            }
        }

        public void RefreshCaptureCursorState() {
            if (_captureCursorCheckBox == null || IsDisposed) return;
            _updatingControls = true;
            try {
                _captureCursorCheckBox.Checked = _getCaptureCursor != null && _getCaptureCursor();
            } finally {
                _updatingControls = false;
            }
        }

        public void RefreshOcrEngineState() {
            if (_ocrEngineCombo == null || IsDisposed) return;
            _updatingControls = true;
            try {
                OcrEngineMode mode = _getOcrEngineMode != null ? _getOcrEngineMode() : OcrEngineMode.Auto;
                int idx = (int)mode;
                if (idx < 0 || idx >= _ocrEngineCombo.Items.Count) idx = 0;
                _ocrEngineCombo.SelectedIndex = idx;
            } finally {
                _updatingControls = false;
            }
        }

        public void RefreshQuickEntryDirState() {
            if (_quickEntryTextBox == null || IsDisposed) return;
            string dir = _getQuickEntryDir != null ? _getQuickEntryDir() : string.Empty;
            _quickEntryTextBox.Text = string.IsNullOrWhiteSpace(dir) ? "未设置" : dir;
        }

        public void RefreshDelaySecondsState() {
            if (_delaySecondsInput == null || IsDisposed) return;
            _updatingControls = true;
            try {
                int sec = _getDelaySeconds != null ? _getDelaySeconds() : 3;
                _delaySecondsInput.Value = AppSettings.ClampDelaySeconds(sec);
            } finally {
                _updatingControls = false;
            }
        }

        public void RefreshHttpNotifyState() {
            if (_httpNotifyCheckBox == null || _httpPortInput == null || IsDisposed) return;
            _updatingControls = true;
            try {
                bool enabled = _getHttpNotifyEnabled != null && _getHttpNotifyEnabled();
                int port = _getHttpNotifyPort != null ? _getHttpNotifyPort() : AppSettings.DefaultHttpNotifyPort;
                _httpNotifyCheckBox.Checked = enabled;
                _httpPortInput.Value = AppSettings.ClampHttpPort(port);
                UpdateHttpStatusLabel(enabled);
            } finally {
                _updatingControls = false;
            }
        }

        private void UpdateHttpStatusLabel(bool enabled) {
            if (_httpStatusLabel == null || IsDisposed) return;
            if (!enabled) {
                _httpStatusLabel.Text = string.Empty;
                _httpStatusLabel.ForeColor = TextSecondary;
                return;
            }
            bool listening = _getHttpNotifyListening != null && _getHttpNotifyListening();
            string status = _getHttpNotifyStatus != null ? _getHttpNotifyStatus() : string.Empty;
            _httpStatusLabel.Text = status;
            _httpStatusLabel.ForeColor = listening ? TextSecondary : Color.FromArgb(185, 28, 28);
        }

        private void OnHttpNotifySettingChanged(object sender, EventArgs e) {
            if (_updatingControls || _applyHttpNotify == null) return;
            bool enabled = _httpNotifyCheckBox.Checked;
            int port = (int)_httpPortInput.Value;
            _applyHttpNotify(enabled, port);
            UpdateHttpStatusLabel(enabled);
        }

        private void OnAutoStartCheckedChanged(object sender, EventArgs e) {
            if (_updatingControls) return;
            bool target = _autoStartCheckBox.Checked;
            string error;
            bool ok;

            _autoStartCheckBox.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try {
                ok = AutoStartHelper.SetEnabled(target, out error);
            } finally {
                Cursor = Cursors.Default;
                _autoStartCheckBox.Enabled = true;
            }

            if (!ok && !string.IsNullOrEmpty(error)) {
                MessageBox.Show(
                    "设置开机自启失败：" + error,
                    "PersonalHub",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
            RefreshAutoStartState();
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            if (e.KeyCode == Keys.Escape) {
                Close();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing) {
            if (disposing && _hotkeyManager != null) {
                _hotkeyManager.BindingsChanged -= OnBindingsChanged;
            }
            base.Dispose(disposing);
        }
    }
}
