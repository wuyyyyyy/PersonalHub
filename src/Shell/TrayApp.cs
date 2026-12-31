using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;
using PersonalHub.Core.Platform;
using PersonalHub.Core.Rendering;
using PersonalHub.Modules.Alerts;
using PersonalHub.Modules.AutoClicker;
using PersonalHub.Modules.AutoTyper;
using PersonalHub.Modules.Ocr;
using PersonalHub.Modules.Recorder;
using PersonalHub.Modules.Screenshot;

namespace PersonalHub.Shell {
    internal sealed class TrayApp : ApplicationContext {
        private const int MaxTooltipLength = 63;
        private const int TrayWatchFastIntervalMs = 1000;
        private const int TrayWatchSteadyIntervalMs = 5000;
        private const int FreshExplorerWindowSeconds = 35;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string className, string windowTitle);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private readonly bool _isAdmin;
        private readonly Icon _windowIcon;
        private readonly Icon _iconNormal;
        private readonly Icon _iconDone;
        private readonly Icon _iconAlert;
        private readonly Control _uiHost;
        private readonly TaskbarMonitorWindow _taskbarMonitor;
        private readonly NotifyIcon _tray;
        private readonly System.Windows.Forms.Timer _trayWatchTimer;
        private readonly System.Windows.Forms.Timer _traySettleTimer;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _alertMenuItem;
        private readonly ToolStripMenuItem _clearAlertMenuItem;
        private readonly AlertService _alertService;
        private readonly LocalHttpNotifier _httpNotifier;
        private readonly AppSettings _settings;
        private readonly HotkeyManager _hotkeyManager;
        private readonly ScreenshotModule _screenshotModule;
        private readonly List<ITrayModule> _modules = new List<ITrayModule>();

        private AlertWindow _alertWindow;
        private SettingsWindow _settingsWindow;
        private IntPtr _attachedTrayWnd;
        private IntPtr _attachedNotifyWnd;
        private bool _trayMounted;
        private int _pendingSettleReattaches;
        private bool _rebuildingIconCache;
        private bool _disposed;

        public TrayApp() {
            _isAdmin = AdminHelper.IsRunningAsAdmin();
            _windowIcon = IconFactory.CreateWindowIcon();
            _iconNormal = IconFactory.CreateTrayIcon(_isAdmin, TrayNoticeState.None);
            _iconDone = IconFactory.CreateTrayIcon(_isAdmin, TrayNoticeState.Done);
            _iconAlert = IconFactory.CreateTrayIcon(_isAdmin, TrayNoticeState.Error);

            // 提前创建隐藏控件句柄，确保后台管道线程回调可靠投递到 UI 线程
            _uiHost = new Control();
            IntPtr unusedHandle = _uiHost.Handle;
            if (unusedHandle == IntPtr.Zero) {
                throw new InvalidOperationException("初始化 UI 线程调度句柄失败。");
            }

            _alertService = new AlertService(_uiHost);
            _alertService.AlertsChanged += UpdateUi;
            _httpNotifier = new LocalHttpNotifier(_alertService);

            string exeDir = Path.GetDirectoryName(Application.ExecutablePath);
            _settings = new AppSettings(Path.Combine(exeDir, "settings.ini"));

            string hotkeyConfigPath = Path.Combine(exeDir, "hotkeys.ini");
            _hotkeyManager = new HotkeyManager(hotkeyConfigPath);
            _hotkeyManager.BindingsChanged += UpdateUi;

            _screenshotModule = new ScreenshotModule(_windowIcon, _hotkeyManager, _settings);
            var recorderModule = new ScreenRecorderModule(
                _windowIcon,
                _hotkeyManager,
                _settings,
                _screenshotModule.StartRecordRegionPicker
            );
            _screenshotModule.SetRecordRegionHandler(recorderModule.StartRecordingRegion);

            _modules.Add(_screenshotModule);
            _modules.Add(recorderModule);
            _modules.Add(new AutoClickerModule(_hotkeyManager));
            _modules.Add(new AutoTyperModule(_windowIcon, _hotkeyManager, _uiHost));

            _menu = new ContextMenuStrip();
            _menu.Items.Add(new ToolStripMenuItem("打开快速入口", null, (s, e) => OpenQuickEntry()));

            var toolsMenu = new ToolStripMenuItem("小工具");
            foreach (var module in _modules) {
                module.StatusChanged += UpdateUi;
                ToolStripItem[] items = module.BuildMenuItems();
                if (items != null) {
                    foreach (var item in items) {
                        toolsMenu.DropDownItems.Add(item);
                    }
                }
            }
            if (toolsMenu.DropDownItems.Count > 0) {
                _menu.Items.Add(toolsMenu);
            } else {
                toolsMenu.Dispose();
            }

            _menu.Items.Add(new ToolStripMenuItem("设置", null, (s, e) => ShowSettingsWindow()));

            _alertMenuItem = new ToolStripMenuItem("消息提醒", null, (s, e) => ShowAlertWindow());
            _menu.Items.Add(_alertMenuItem);

            _clearAlertMenuItem = new ToolStripMenuItem("清除提醒", null, (s, e) => _alertService.ClearAlerts());
            _clearAlertMenuItem.Visible = false;
            _menu.Items.Add(_clearAlertMenuItem);

            _menu.Items.Add(new ToolStripSeparator());

            if (_isAdmin) {
                var adminItem = new ToolStripMenuItem("当前已是管理员权限");
                adminItem.Enabled = false;
                _menu.Items.Add(adminItem);
            } else {
                _menu.Items.Add(new ToolStripMenuItem("以管理员权限重启", null, (s, e) => RestartAsAdmin()));
            }

            _menu.Items.Add(new ToolStripMenuItem("退出", null, (s, e) => ExitApp()));

            // 先放行 TaskbarCreated 消息并创建隐藏顶层监听窗，避免管理员权限下 UIPI 拦截资源管理器托盘重建广播
            TaskbarMonitorWindow.AllowProcessWideTaskbarCreated();
            _taskbarMonitor = new TaskbarMonitorWindow(OnTaskbarCreatedBroadcast);

            _tray = new NotifyIcon {
                Icon = _iconNormal,
                ContextMenuStrip = _menu,
                Visible = false
            };
            _tray.MouseDoubleClick += OnTrayMouseDoubleClick;

            _traySettleTimer = new System.Windows.Forms.Timer();
            _traySettleTimer.Tick += OnTraySettleTimerTick;

            _trayWatchTimer = new System.Windows.Forms.Timer();
            _trayWatchTimer.Interval = TrayWatchFastIntervalMs;
            _trayWatchTimer.Tick += OnTrayWatchTimerTick;

            try {
                foreach (var module in _modules) {
                    module.Start();
                }
                _alertService.Start();
                _httpNotifier.Configure(_settings.HttpNotifyEnabled, _settings.HttpNotifyPort, _settings.HttpNotifyToken);
            } catch {
                CleanupResources();
                throw;
            }

            UpdateUi();
            TryInitialTrayAttach();
            _trayWatchTimer.Start();
        }

        private static bool TryGetTaskbarHandles(out IntPtr trayWnd, out IntPtr notifyWnd) {
            trayWnd = FindWindow("Shell_TrayWnd", null);
            notifyWnd = trayWnd != IntPtr.Zero
                ? FindWindowEx(trayWnd, IntPtr.Zero, "TrayNotifyWnd", null)
                : IntPtr.Zero;
            return trayWnd != IntPtr.Zero && notifyWnd != IntPtr.Zero;
        }

        private static bool IsExplorerRecentlyStarted(IntPtr trayWnd, int withinSeconds) {
            if (trayWnd == IntPtr.Zero) return true;
            try {
                uint pid;
                GetWindowThreadProcessId(trayWnd, out pid);
                if (pid == 0) return false;
                using (Process proc = Process.GetProcessById((int)pid)) {
                    TimeSpan age = DateTime.Now - proc.StartTime;
                    return age.TotalSeconds >= -5 && age.TotalSeconds <= withinSeconds;
                }
            } catch {
                return false;
            }
        }

        private void TryInitialTrayAttach() {
            IntPtr trayWnd, notifyWnd;
            if (TryGetTaskbarHandles(out trayWnd, out notifyWnd)) {
                MountTrayIcon(trayWnd, notifyWnd, false);
                // 若刚开机登录（explorer.exe 启动不足 35 秒），Win11 XAML 托盘宿主可能仍在异步初始化，额外补挂两次确保可见
                if (IsExplorerRecentlyStarted(trayWnd, FreshExplorerWindowSeconds)) {
                    ScheduleSettleReattach(2, 3000);
                }
            } else {
                _trayMounted = false;
                _attachedTrayWnd = IntPtr.Zero;
                _attachedNotifyWnd = IntPtr.Zero;
                _trayWatchTimer.Interval = TrayWatchFastIntervalMs;
            }
        }

        private void MountTrayIcon(IntPtr trayWnd, IntPtr notifyWnd, bool forceToggle) {
            if (_disposed) return;
            try {
                if (forceToggle || _tray.Visible) {
                    _tray.Visible = false;
                }
                _tray.Icon = GetCurrentTrayIcon();
                _tray.Visible = true;
                _trayMounted = true;
                _attachedTrayWnd = trayWnd;
                _attachedNotifyWnd = notifyWnd;
                _trayWatchTimer.Interval = TrayWatchSteadyIntervalMs;
            } catch {
                _trayMounted = false;
                _trayWatchTimer.Interval = TrayWatchFastIntervalMs;
            }
            UpdateUi();
        }

        private void ReattachTrayIcon(bool scheduleSettle) {
            if (_disposed) return;
            IntPtr trayWnd, notifyWnd;
            if (!TryGetTaskbarHandles(out trayWnd, out notifyWnd)) {
                _trayMounted = false;
                _attachedTrayWnd = IntPtr.Zero;
                _attachedNotifyWnd = IntPtr.Zero;
                _trayWatchTimer.Interval = TrayWatchFastIntervalMs;
                return;
            }
            MountTrayIcon(trayWnd, notifyWnd, true);
            if (scheduleSettle) {
                ScheduleSettleReattach(1, 2500);
            }
        }

        private void ScheduleSettleReattach(int count, int delayMs) {
            if (_disposed || count <= 0) return;
            if (count > _pendingSettleReattaches) {
                _pendingSettleReattaches = count;
            }
            _traySettleTimer.Stop();
            _traySettleTimer.Interval = delayMs;
            _traySettleTimer.Start();
        }

        private void OnTaskbarCreatedBroadcast() {
            if (_disposed) return;
            ReattachTrayIcon(true);
        }

        private void OnTraySettleTimerTick(object sender, EventArgs e) {
            _traySettleTimer.Stop();
            if (_disposed) return;

            IntPtr trayWnd, notifyWnd;
            if (TryGetTaskbarHandles(out trayWnd, out notifyWnd)) {
                MountTrayIcon(trayWnd, notifyWnd, true);
                _pendingSettleReattaches--;
                if (_pendingSettleReattaches > 0) {
                    _traySettleTimer.Interval = 5000;
                    _traySettleTimer.Start();
                }
            } else {
                _pendingSettleReattaches = 0;
                _trayMounted = false;
                _trayWatchTimer.Interval = TrayWatchFastIntervalMs;
            }
        }

        private void OnTrayWatchTimerTick(object sender, EventArgs e) {
            if (_disposed) return;
            IntPtr trayWnd, notifyWnd;
            if (!TryGetTaskbarHandles(out trayWnd, out notifyWnd)) {
                if (_trayMounted) {
                    _trayMounted = false;
                    _attachedTrayWnd = IntPtr.Zero;
                    _attachedNotifyWnd = IntPtr.Zero;
                    _trayWatchTimer.Interval = TrayWatchFastIntervalMs;
                }
                return;
            }

            if (!_trayMounted || trayWnd != _attachedTrayWnd || notifyWnd != _attachedNotifyWnd) {
                bool fresh = IsExplorerRecentlyStarted(trayWnd, FreshExplorerWindowSeconds);
                MountTrayIcon(trayWnd, notifyWnd, true);
                if (fresh) {
                    ScheduleSettleReattach(2, 2500);
                }
            }
        }

        private void OnTrayMouseDoubleClick(object sender, MouseEventArgs e) {
            if (e.Button != MouseButtons.Left) return;
            OpenQuickEntry();
        }

        private void OpenQuickEntry() {
            string dir = _settings.QuickEntryDir;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) {
                string prompt = string.IsNullOrWhiteSpace(dir)
                    ? "尚未设置快速入口文件夹，是否现在选择一个文件夹？"
                    : string.Format("找不到快速入口目录：{0}\r\n\r\n是否重新选择一个文件夹？", dir);
                DialogResult ans = MessageBox.Show(
                    prompt,
                    "PersonalHub",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );
                if (ans != DialogResult.Yes) return;

                using (var dlg = new FolderBrowserDialog()) {
                    dlg.Description = "选择快速入口文件夹";
                    dlg.ShowNewFolderButton = true;
                    if (dlg.ShowDialog() != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath)) {
                        return;
                    }
                    dir = dlg.SelectedPath;
                    _settings.QuickEntryDir = dir;
                    _settings.Save();
                    if (_settingsWindow != null && !_settingsWindow.IsDisposed) {
                        _settingsWindow.RefreshQuickEntryDirState();
                    }
                }
            }
            try {
                Process.Start(new ProcessStartInfo {
                    FileName = dir,
                    UseShellExecute = true
                });
            } catch (Exception ex) {
                MessageBox.Show(
                    "无法打开目录：" + ex.Message,
                    "PersonalHub",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
        }

        private void ShowAlertWindow() {
            if (_alertWindow != null && !_alertWindow.IsDisposed) {
                _alertWindow.RefreshList();
                if (_alertWindow.WindowState == FormWindowState.Minimized) {
                    _alertWindow.WindowState = FormWindowState.Normal;
                }
                _alertWindow.Activate();
                return;
            }
            _alertWindow = new AlertWindow(_alertService, _windowIcon);
            _alertWindow.FormClosed += (s, e) => { _alertWindow = null; };
            _alertWindow.Show();
            _alertWindow.Activate();
        }

        private void ShowSettingsWindow() {
            if (_settingsWindow != null && !_settingsWindow.IsDisposed) {
                _settingsWindow.RefreshAllGeneralStates();
                _settingsWindow.UpdateModuleStatus(BuildModuleStatusText());
                if (_settingsWindow.WindowState == FormWindowState.Minimized) {
                    _settingsWindow.WindowState = FormWindowState.Normal;
                }
                _settingsWindow.Activate();
                return;
            }
            var entries = new List<HotkeyEntry>();
            foreach (var module in _modules) {
                HotkeyEntry[] modEntries = module.GetHotkeyEntries();
                if (modEntries != null) {
                    entries.AddRange(modEntries);
                }
            }
            _settingsWindow = new SettingsWindow(
                _isAdmin,
                BuildModuleStatusText(),
                _hotkeyManager,
                entries,
                OpenQuickEntry,
                RestartAsAdmin,
                RebuildIconCache,
                () => _settings.QuickEntryDir,
                dir => {
                    _settings.QuickEntryDir = dir;
                    _settings.Save();
                },
                () => _screenshotModule.DelaySeconds,
                sec => { _screenshotModule.DelaySeconds = sec; },
                () => _screenshotModule.CaptureCursor,
                val => { _screenshotModule.CaptureCursor = val; },
                () => _screenshotModule.OcrEngineMode,
                mode => { _screenshotModule.OcrEngineMode = mode; },
                () => _settings.HttpNotifyEnabled,
                () => _settings.HttpNotifyPort,
                ApplyHttpNotifySettings,
                () => _httpNotifier.GetStatusSummary(),
                () => _httpNotifier.IsListening,
                _windowIcon
            );
            _settingsWindow.FormClosed += (s, e) => { _settingsWindow = null; };
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        private bool ApplyHttpNotifySettings(bool enabled, int port) {
            int clamped = AppSettings.ClampHttpPort(port);
            _settings.HttpNotifyEnabled = enabled;
            _settings.HttpNotifyPort = clamped;
            _settings.Save();
            return _httpNotifier.Configure(enabled, clamped, _settings.HttpNotifyToken);
        }

        private void RebuildIconCache() {
            if (_rebuildingIconCache) return;

            DialogResult confirm = MessageBox.Show(
                "重建图标缓存会短暂重启资源管理器（桌面和任务栏会闪一下，已打开的文件夹窗口会关闭），是否继续？",
                "PersonalHub",
                MessageBoxButtons.OKCancel,
                MessageBoxIcon.Question
            );
            if (confirm != DialogResult.OK) return;

            _rebuildingIconCache = true;
            ThreadPool.QueueUserWorkItem(_ => {
                IconCacheResult result = IconCacheHelper.Rebuild();
                if (_disposed) return;

                try {
                    _uiHost.BeginInvoke((Action)(() => {
                        _rebuildingIconCache = false;
                        if (_disposed) return;

                        // 重新挂载托盘图标，确保资源管理器重启后图标立即可见
                        ReattachTrayIcon(true);

                        if (!string.IsNullOrEmpty(result.ErrorMessage)) {
                            MessageBox.Show(
                                "重建图标缓存时出错：" + result.ErrorMessage,
                                "PersonalHub",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning
                            );
                        } else if (!result.ExplorerRestarted) {
                            MessageBox.Show(
                                string.Format("已清理 {0} 个缓存文件，但自动重启资源管理器失败，请手动启动 explorer.exe。", result.DeletedCount),
                                "PersonalHub",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning
                            );
                        } else {
                            string extra = result.SkippedCount > 0
                                ? string.Format("（跳过 {0} 个占用中的文件）", result.SkippedCount)
                                : string.Empty;
                            string msg = string.Format("已清理 {0} 个图标/缩略图缓存文件{1}，资源管理器已重启并刷新图标。", result.DeletedCount, extra);
                            if (result.HasBlackSquareOverlayRisk) {
                                msg += "\r\n\r\n提示：检测到注册表 Shell Icons\\29 指向 shell32.dll,-50，这是 Windows 10/11 下快捷方式变成纯黑方块的常见诱因。";
                            }
                            MessageBox.Show(
                                msg,
                                "PersonalHub",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information
                            );
                        }
                    }));
                } catch {
                    _rebuildingIconCache = false;
                }
            });
        }

        private void RestartAsAdmin() {
            string error;
            bool launched = AdminHelper.TryRestartAsAdmin(Process.GetCurrentProcess().Id, out error);
            if (launched) {
                // 延迟到当前事件栈退出后再清理窗体与托盘资源，避免在按钮 Click 内同步销毁自身窗体
                if (!_disposed && _uiHost != null && _uiHost.IsHandleCreated) {
                    _uiHost.BeginInvoke((Action)ExitApp);
                } else {
                    ExitApp();
                }
            } else if (!string.IsNullOrEmpty(error)) {
                MessageBox.Show(
                    "以管理员权限重启失败：" + error,
                    "PersonalHub",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
        }

        private string BuildModuleStatusText() {
            var parts = new List<string>();
            foreach (var module in _modules) {
                string text = module.GetStatusText();
                if (!string.IsNullOrWhiteSpace(text)) {
                    parts.Add(text);
                }
            }
            return string.Join(" | ", parts.ToArray());
        }

        private Icon GetCurrentTrayIcon() {
            int errorCount, doneCount;
            _alertService.GetCounts(out errorCount, out doneCount);
            if (errorCount > 0) return _iconAlert;
            if (doneCount > 0) return _iconDone;
            return _iconNormal;
        }

        private void UpdateUi() {
            if (_disposed) return;

            int errorCount, doneCount;
            _alertService.GetCounts(out errorCount, out doneCount);
            bool hasError = errorCount > 0;
            bool hasDone = doneCount > 0;
            bool hasAny = hasError || hasDone;

            _tray.Icon = hasError ? _iconAlert : (hasDone ? _iconDone : _iconNormal);
            if (hasError && hasDone) {
                _alertMenuItem.Text = string.Format("消息提醒 (错 {0} / 完 {1})", errorCount, doneCount);
            } else if (hasError) {
                _alertMenuItem.Text = string.Format("消息提醒 (错 {0})", errorCount);
            } else if (hasDone) {
                _alertMenuItem.Text = string.Format("消息提醒 (完 {0})", doneCount);
            } else {
                _alertMenuItem.Text = "消息提醒";
            }
            _clearAlertMenuItem.Visible = hasAny;

            string privShort = _isAdmin ? "管理员" : "普通";
            string tooltip;
            if (hasError) {
                AlertEntry latest = _alertService.GetLatestByKind(AlertKind.Error) ?? _alertService.GetLatestAlert();
                string summary = latest == null ? string.Empty : (latest.Source + ": " + latest.Message.Replace("\r", " ").Replace("\n", " "));
                string badge = hasDone
                    ? string.Format("错:{0} 完:{1}|{2}", errorCount, doneCount, privShort)
                    : string.Format("错误:{0}|{1}", errorCount, privShort);
                tooltip = string.Format("PersonalHub [{0}] {1}", badge, summary);
            } else if (hasDone) {
                AlertEntry latest = _alertService.GetLatestByKind(AlertKind.Done) ?? _alertService.GetLatestAlert();
                string summary = latest == null ? string.Empty : (latest.Source + ": " + latest.Message.Replace("\r", " ").Replace("\n", " "));
                tooltip = string.Format("PersonalHub [完成:{0}|{1}] {2}", doneCount, privShort, summary);
            } else {
                string modStatus = BuildModuleStatusText();
                tooltip = string.Format("PersonalHub [{0}权限] {1}", privShort, modStatus);
            }

            if (tooltip.Length > MaxTooltipLength) {
                tooltip = tooltip.Substring(0, MaxTooltipLength - 3) + "...";
            }
            _tray.Text = tooltip;

            if (_settingsWindow != null && !_settingsWindow.IsDisposed) {
                _settingsWindow.UpdateModuleStatus(BuildModuleStatusText());
            }
        }

        private void CleanupResources() {
            if (_disposed) return;
            _disposed = true;

            CloseWindowSafely(ref _alertWindow);
            CloseWindowSafely(ref _settingsWindow);

            foreach (var module in _modules) {
                try { module.Dispose(); } catch { }
            }
            _modules.Clear();

            try { _trayWatchTimer.Stop(); _trayWatchTimer.Dispose(); } catch { }
            try { _traySettleTimer.Stop(); _traySettleTimer.Dispose(); } catch { }
            try { _taskbarMonitor.Dispose(); } catch { }
            try { OcrService.Shutdown(); } catch { }
            try { _hotkeyManager.Dispose(); } catch { }
            try { _httpNotifier.Dispose(); } catch { }
            try { _alertService.Dispose(); } catch { }

            if (_tray != null) {
                try { _tray.Visible = false; } catch { }
                try { _tray.Dispose(); } catch { }
            }
            if (_menu != null) { try { _menu.Dispose(); } catch { } }
            if (_uiHost != null) { try { _uiHost.Dispose(); } catch { } }
            if (_iconNormal != null) { try { _iconNormal.Dispose(); } catch { } }
            if (_iconDone != null) { try { _iconDone.Dispose(); } catch { } }
            if (_iconAlert != null) { try { _iconAlert.Dispose(); } catch { } }
            if (_windowIcon != null) { try { _windowIcon.Dispose(); } catch { } }
        }

        private static void CloseWindowSafely<T>(ref T window) where T : Form {
            T target = window;
            window = null;
            if (target != null && !target.IsDisposed) {
                target.Close();
                if (!target.IsDisposed) {
                    target.Dispose();
                }
            }
        }

        private void ExitApp() {
            CleanupResources();
            ExitThread();
        }
    }
}
