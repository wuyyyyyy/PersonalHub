using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;

namespace PersonalHub.Modules.AutoClicker {
    internal sealed class AutoClickerModule : ITrayModule {
        private static class Native {
            public const uint VK_CONTROL = 0x11;
            public const uint VK_MENU = 0x12;    // Alt
            public const uint VK_SHIFT = 0x10;
            public const uint VK_MBUTTON = 0x04; // 鼠标中键（按下滚轮）
            public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
            public const uint MOUSEEVENTF_LEFTUP = 0x0004;

            [DllImport("user32.dll")]
            public static extern short GetAsyncKeyState(int vKey);

            [DllImport("user32.dll")]
            public static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);
        }

        public const string ToggleHotkeyId = "clicker.toggle";
        public const string StopHotkeyId = "clicker.stop";

        private static readonly int[] Intervals = new[] { 20, 50, 100, 200 };
        private static readonly HotkeyBinding DefaultToggleBinding = new HotkeyBinding(
            HotkeyBinding.ModControl | HotkeyBinding.ModAlt,
            Keys.I
        );
        private static readonly HotkeyBinding DefaultStopBinding = new HotkeyBinding(0, Keys.Escape);

        private readonly HotkeyManager _hotkeys;
        private readonly System.Windows.Forms.Timer _pollTimer;
        private readonly ToolStripMenuItem[] _freqItems;
        private readonly ToolStripMenuItem _rootMenuItem;
        private readonly object _timerLock = new object();

        private System.Threading.Timer _clickTimer;
        private int _stopTempToken;
        private volatile bool _toggleRunning;
        private volatile bool _holdRunning;
        private volatile bool _clicking;
        private bool _stopFallbackActive;
        private bool _started;
        private bool _disposed;
        private int _intervalMs = 50;

        public string Name {
            get { return "连点器"; }
        }

        public event Action StatusChanged;

        public AutoClickerModule(HotkeyManager hotkeyManager) {
            _hotkeys = hotkeyManager;
            _hotkeys.BindingsChanged += OnHotkeysBindingsChanged;

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = 25;
            _pollTimer.Tick += (s, e) => OnPollTick();

            _rootMenuItem = new ToolStripMenuItem("连点器");
            var freqMenu = new ToolStripMenuItem("点击间隔");
            _freqItems = new ToolStripMenuItem[Intervals.Length];
            for (int i = 0; i < Intervals.Length; i++) {
                int ms = Intervals[i];
                var item = new ToolStripMenuItem(ms + " ms", null, (s, e) => SetInterval(ms));
                item.Checked = (ms == _intervalMs);
                _freqItems[i] = item;
                freqMenu.DropDownItems.Add(item);
            }
            _rootMenuItem.DropDownItems.Add(freqMenu);
        }

        public void Start() {
            if (_started || _disposed) return;
            _hotkeys.Register(ToggleHotkeyId, Name, "切换连点", DefaultToggleBinding, OnToggleHotkey);
            _hotkeys.RegisterDynamicGlobal(StopHotkeyId, Name, "停止连点", DefaultStopBinding);
            _pollTimer.Start();
            _started = true;
        }

        public ToolStripItem[] BuildMenuItems() {
            return new ToolStripItem[] { _rootMenuItem };
        }

        public HotkeyEntry[] GetHotkeyEntries() {
            // 切换连点与停止连点均由 HotkeyManager 管理（支持热切换），此处仅保留无法做键盘热切换的鼠标按住操作
            return new HotkeyEntry[] {
                new HotkeyEntry(Name, "按住 Ctrl + Alt + 鼠标中键", "按住连点")
            };
        }

        public string GetStatusText() {
            HotkeyInfo info = _hotkeys.GetInfo(ToggleHotkeyId);
            if (info != null && !info.IsRegistered) {
                return "连点热键被占用";
            }
            return "连点 " + _intervalMs + "ms";
        }

        private static bool IsKeyDown(uint vk) {
            return (Native.GetAsyncKeyState((int)vk) & 0x8000) != 0;
        }

        private void OnHotkeysBindingsChanged() {
            if (_toggleRunning && !_disposed) {
                RefreshStopTempRegistration();
            }
        }

        private void RefreshStopTempRegistration() {
            if (_stopTempToken > 0) {
                _hotkeys.UnregisterTemporary(_stopTempToken);
                _stopTempToken = 0;
            }
            HotkeyBinding stop = _hotkeys.GetBinding(StopHotkeyId);
            if (!stop.IsValid) stop = DefaultStopBinding;

            _stopTempToken = _hotkeys.TryRegisterTemporary(stop.Modifiers, stop.Key, OnEmergencyStop);
            if (_stopTempToken > 0) {
                _stopFallbackActive = false;
            } else {
                Native.GetAsyncKeyState((int)stop.Key);
                _stopFallbackActive = true;
            }
        }

        private void OnToggleHotkey() {
            SetToggleRunning(!_toggleRunning);
        }

        private void OnEmergencyStop() {
            if (_toggleRunning) {
                SetToggleRunning(false);
            }
        }

        private void SetToggleRunning(bool enabled) {
            if (_toggleRunning == enabled) return;
            _toggleRunning = enabled;
            if (enabled) {
                // 仅在开关连点开启期间动态占用急停热键（默认 Esc），避免平时干扰其他程序
                RefreshStopTempRegistration();
            } else {
                _stopFallbackActive = false;
                if (_stopTempToken > 0) {
                    _hotkeys.UnregisterTemporary(_stopTempToken);
                    _stopTempToken = 0;
                }
            }
            SyncClickingState();
        }

        private void OnPollTick() {
            if (_disposed) return;

            if (_toggleRunning && _stopFallbackActive) {
                HotkeyBinding stop = _hotkeys.GetBinding(StopHotkeyId);
                if (!stop.IsValid) stop = DefaultStopBinding;
                bool modsOk =
                    (((stop.Modifiers & HotkeyBinding.ModControl) == 0) || IsKeyDown(Native.VK_CONTROL)) &&
                    (((stop.Modifiers & HotkeyBinding.ModAlt) == 0) || IsKeyDown(Native.VK_MENU)) &&
                    (((stop.Modifiers & HotkeyBinding.ModShift) == 0) || IsKeyDown(Native.VK_SHIFT));
                if (modsOk && (Native.GetAsyncKeyState((int)stop.Key) & 0x8001) != 0) {
                    SetToggleRunning(false);
                    return;
                }
            }

            bool held = IsKeyDown(Native.VK_CONTROL) && IsKeyDown(Native.VK_MENU) && IsKeyDown(Native.VK_MBUTTON);
            if (held != _holdRunning) {
                _holdRunning = held;
                SyncClickingState();
            }
        }

        private void SetInterval(int ms) {
            _intervalMs = ms;
            for (int i = 0; i < _freqItems.Length; i++) {
                _freqItems[i].Checked = (Intervals[i] == ms);
            }
            lock (_timerLock) {
                if (_clicking && _clickTimer != null) {
                    _clickTimer.Change(0, _intervalMs);
                }
            }
            RaiseStatusChanged();
        }

        private void SyncClickingState() {
            bool shouldClick = _toggleRunning || _holdRunning;
            lock (_timerLock) {
                if (shouldClick && !_clicking) {
                    _clicking = true;
                    _clickTimer = new System.Threading.Timer(OnClickTick, null, 0, _intervalMs);
                } else if (!shouldClick && _clicking) {
                    _clicking = false;
                    StopTimerUnsafe();
                }
            }
            RaiseStatusChanged();
        }

        private void OnClickTick(object state) {
            if (_clicking && !_disposed) {
                Native.mouse_event(Native.MOUSEEVENTF_LEFTDOWN | Native.MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
            }
        }

        private void StopTimerUnsafe() {
            var t = _clickTimer;
            _clickTimer = null;
            if (t != null) t.Dispose();
        }

        private void RaiseStatusChanged() {
            var handler = StatusChanged;
            if (handler != null) handler();
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            _hotkeys.BindingsChanged -= OnHotkeysBindingsChanged;
            _toggleRunning = false;
            _holdRunning = false;
            _clicking = false;
            _stopFallbackActive = false;

            if (_stopTempToken > 0) {
                _hotkeys.UnregisterTemporary(_stopTempToken);
                _stopTempToken = 0;
            }

            _pollTimer.Stop();
            _pollTimer.Dispose();

            lock (_timerLock) {
                StopTimerUnsafe();
            }
        }
    }
}
