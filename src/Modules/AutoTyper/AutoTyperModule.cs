using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;

namespace PersonalHub.Modules.AutoTyper {
    /// <summary>
    /// 模拟键入模块（单热键两段式 + 非置顶单例小窗）：
    /// - 第一次按 Ctrl+Alt+V（小窗未打开）：弹出单例小窗并自动预填选中剪贴板短文本；
    /// - 切换并点中目标密码框 / Linux 终端后，第二次按 Ctrl+Alt+V：不抢焦点，等待松键后通过硬件扫描码逐字键入；
    /// - 键入过程中动态启用 Esc 急停（再次按触发热键也可中止），结束后默认自动关闭并清空小窗内存。
    /// </summary>
    internal sealed class AutoTyperModule : ITrayModule {
        public const string AutoTyperScope = "autotyper";
        public const string TriggerHotkeyId = "autotyper.trigger";
        public const string StopHotkeyId = "autotyper.stop";
        public const string CloseHotkeyId = "autotyper.close";
        public const int MaxChars = 512;
        public const int DefaultCharDelayMs = 20;

        private static readonly HotkeyBinding DefaultTriggerBinding = new HotkeyBinding(
            HotkeyBinding.ModControl | HotkeyBinding.ModAlt,
            Keys.V
        );
        private static readonly HotkeyBinding DefaultStopBinding = new HotkeyBinding(0, Keys.Escape);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const uint GA_ROOT = 2;

        private readonly Icon _windowIcon;
        private readonly HotkeyManager _hotkeys;
        private readonly Control _uiHost;
        private readonly ToolStripMenuItem _menuItem;

        private AutoTyperWindow _window;
        private int _stopTempToken;
        private HotkeyBinding _activeStopBinding;
        private volatile bool _isTyping;
        private volatile bool _cancelRequested;
        private bool _disposed;

        public string Name {
            get { return "模拟键入"; }
        }

        public event Action StatusChanged;

        public AutoTyperModule(Icon windowIcon, HotkeyManager hotkeyManager, Control uiHost) {
            _windowIcon = windowIcon;
            _hotkeys = hotkeyManager;
            _uiHost = uiHost;
            _menuItem = new ToolStripMenuItem("模拟键入", null, (s, e) => ShowOrActivateFromMenu());
            if (_hotkeys != null) {
                _hotkeys.BindingsChanged += OnHotkeyBindingsChanged;
            }
        }

        public void Start() {
            if (_disposed) return;

            // 严格 1 对 1：主触发热键、键入急停键与小窗关闭键全部开放热切换
            _hotkeys.Register(TriggerHotkeyId, Name, "唤出或输出模拟键入", DefaultTriggerBinding, OnTriggerHotkey);
            _hotkeys.RegisterDynamicGlobal(StopHotkeyId, Name, "停止模拟键入", DefaultStopBinding);
            _hotkeys.RegisterLocal(CloseHotkeyId, AutoTyperScope, Name, "关闭小窗", DefaultStopBinding);

            RaiseStatusChanged();
        }

        public ToolStripItem[] BuildMenuItems() {
            return new ToolStripItem[] { _menuItem };
        }

        private void ShowOrActivateFromMenu() {
            if (_disposed) return;
            if (_isTyping) {
                CancelTyping();
                return;
            }
            if (_window != null && !_window.IsDisposed) {
                BringWindowToFront();
                _window.FocusEditorAndSelectAll();
                return;
            }
            OpenSingletonWindow();
        }

        public HotkeyEntry[] GetHotkeyEntries() {
            return new HotkeyEntry[0];
        }

        public string GetStatusText() {
            if (_isTyping) return "正在键入";
            HotkeyInfo info = _hotkeys.GetInfo(TriggerHotkeyId);
            if (info != null && !info.IsRegistered) {
                return "模拟键入热键被占用";
            }
            return string.Empty;
        }

        private string GetTriggerDisplayText() {
            HotkeyInfo info = _hotkeys != null ? _hotkeys.GetInfo(TriggerHotkeyId) : null;
            return info != null ? info.CurrentBinding.ToDisplayString() : DefaultTriggerBinding.ToDisplayString();
        }

        private void OnHotkeyBindingsChanged() {
            if (_window != null && !_window.IsDisposed) {
                _window.UpdateHotkeyDisplay(GetTriggerDisplayText());
            }
        }

        private void OnTriggerHotkey() {
            if (_disposed) return;

            // 状态 3：正在键入中 → 再次按触发热键立即急停
            if (_isTyping) {
                CancelTyping();
                return;
            }

            // 状态 0：单例小窗不存在 → 呼出小窗并自动预填剪贴板短文本
            if (_window == null || _window.IsDisposed) {
                OpenSingletonWindow();
                return;
            }

            // 状态 1：小窗已存在，且当前焦点还在小窗自己身上 → 防“自己往自己框里打字”
            IntPtr fg = GetForegroundWindow();
            if (IsWindowOrChildOf(fg, _window.Handle)) {
                _window.ShowTemporaryHint(
                    string.Format("请先点击目标输入位置，再按 {0} 输出", GetTriggerDisplayText()),
                    false
                );
                return;
            }

            // 状态 2：小窗已在后台、用户已点中目标位置 → 校验并输出到当前焦点
            string text = _window.CurrentText;
            if (string.IsNullOrEmpty(text)) {
                BringWindowToFront();
                _window.ShowTemporaryHint("当前没有待输出内容，请先输入或粘贴文本", false);
                return;
            }
            if (text.Length > MaxChars) {
                BringWindowToFront();
                _window.ShowTemporaryHint(string.Format("内容超过 {0} 字安全上限，请精简后再输出", MaxChars), true);
                return;
            }

            bool keepOpen = _window.KeepOpenAfterType;
            BeginTypingAsync(text, keepOpen);
        }

        private void OpenSingletonWindow() {
            string prefill = TryReadShortClipboardText(MaxChars);
            var win = new AutoTyperWindow(GetTriggerDisplayText(), MaxChars, _hotkeys, _windowIcon);
            win.FormClosed += (s, e) => {
                if (_window == win) {
                    _window = null;
                }
                win.Dispose();
            };
            _window = win;
            win.Show();
            win.Activate();
            win.BringToFront();
            if (!string.IsNullOrEmpty(prefill)) {
                win.PrefillTextSelected(prefill);
            } else {
                win.FocusEditorAndSelectAll();
            }
        }

        private void BringWindowToFront() {
            if (_window == null || _window.IsDisposed) return;
            if (_window.WindowState == FormWindowState.Minimized) {
                _window.WindowState = FormWindowState.Normal;
            }
            _window.Activate();
            _window.BringToFront();
        }

        private void BeginTypingAsync(string text, bool keepOpen) {
            _isTyping = true;
            _cancelRequested = false;
            _activeStopBinding = _hotkeys.GetBinding(StopHotkeyId);
            if (!_activeStopBinding.IsValid) _activeStopBinding = DefaultStopBinding;
            _stopTempToken = _hotkeys.TryRegisterTemporary(
                _activeStopBinding.Modifiers,
                _activeStopBinding.Key,
                CancelTyping
            );
            RaiseStatusChanged();

            var worker = new Thread(() => {
                bool completed = false;
                try {
                    if (HardwareKeySender.WaitForModifiersReleased(2500, ShouldCancel)) {
                        completed = HardwareKeySender.TypeText(text, DefaultCharDelayMs, ShouldCancel);
                    }
                } catch {
                } finally {
                    PostToUi(() => FinishTypingOnUi(keepOpen, completed));
                }
            });
            worker.IsBackground = true;
            worker.Name = "PersonalHub.AutoTyper";
            worker.Start();
        }

        private bool ShouldCancel() {
            if (_cancelRequested || _disposed) return true;
            if (_stopTempToken <= 0 && _activeStopBinding.IsValid && _activeStopBinding.Modifiers == 0) {
                if ((GetAsyncKeyState((int)_activeStopBinding.Key) & 0x8000) != 0) {
                    _cancelRequested = true;
                    return true;
                }
            }
            return false;
        }

        private void CancelTyping() {
            _cancelRequested = true;
        }

        private void FinishTypingOnUi(bool keepOpen, bool completed) {
            _isTyping = false;
            if (_stopTempToken > 0) {
                try { _hotkeys.UnregisterTemporary(_stopTempToken); } catch { }
                _stopTempToken = 0;
            }
            RaiseStatusChanged();

            if (_disposed) return;

            if (!keepOpen && _window != null && !_window.IsDisposed) {
                AutoTyperWindow win = _window;
                _window = null;
                win.Close();
                if (!win.IsDisposed) win.Dispose();
            } else if (keepOpen && !completed && _window != null && !_window.IsDisposed) {
                _window.ShowTemporaryHint("已中止本次模拟键入", false);
            }
        }

        private void PostToUi(Action action) {
            if (_disposed || action == null) return;
            try {
                if (_uiHost != null && !_uiHost.IsDisposed && _uiHost.IsHandleCreated) {
                    _uiHost.BeginInvoke(action);
                    return;
                }
                if (_window != null && !_window.IsDisposed && _window.IsHandleCreated) {
                    _window.BeginInvoke(action);
                    return;
                }
            } catch {
            }
            action();
        }

        private static bool IsWindowOrChildOf(IntPtr candidate, IntPtr rootWindow) {
            if (candidate == IntPtr.Zero || rootWindow == IntPtr.Zero) return false;
            if (candidate == rootWindow) return true;
            try {
                return GetAncestor(candidate, GA_ROOT) == rootWindow;
            } catch {
                return false;
            }
        }

        private static string TryReadShortClipboardText(int maxChars) {
            try {
                if (!Clipboard.ContainsText()) return string.Empty;
                string text = Clipboard.GetText();
                if (string.IsNullOrEmpty(text) || text.Length > maxChars) return string.Empty;
                return text;
            } catch {
                return string.Empty;
            }
        }

        private void RaiseStatusChanged() {
            var handler = StatusChanged;
            if (handler != null) handler();
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            _cancelRequested = true;

            if (_hotkeys != null) {
                _hotkeys.BindingsChanged -= OnHotkeyBindingsChanged;
                if (_stopTempToken > 0) {
                    try { _hotkeys.UnregisterTemporary(_stopTempToken); } catch { }
                    _stopTempToken = 0;
                }
            }

            if (_window != null && !_window.IsDisposed) {
                AutoTyperWindow win = _window;
                _window = null;
                win.Close();
                if (!win.IsDisposed) win.Dispose();
            }
        }
    }
}
