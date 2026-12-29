using System;
using System.Drawing;
using System.Windows.Forms;
using PersonalHub.Core;
using PersonalHub.Core.Hotkeys;

namespace PersonalHub.Modules.Recorder {
    internal sealed class ScreenRecorderModule : ITrayModule {
        public const string StartHotkeyId = "recorder.start";
        public const string PauseHotkeyId = "recorder.pause";
        public const string StopHotkeyId = "recorder.stop";

        private static readonly HotkeyBinding DefaultStartBinding = new HotkeyBinding(
            HotkeyBinding.ModAlt | HotkeyBinding.ModShift,
            Keys.R
        );
        private static readonly HotkeyBinding DefaultPauseBinding = new HotkeyBinding(
            HotkeyBinding.ModAlt | HotkeyBinding.ModShift,
            Keys.P
        );
        private static readonly HotkeyBinding DefaultStopBinding = new HotkeyBinding(
            HotkeyBinding.ModAlt | HotkeyBinding.ModShift,
            Keys.S
        );

        private readonly Icon _windowIcon;
        private readonly HotkeyManager _hotkeys;
        private readonly AppSettings _settings;
        private readonly Action<Action<Rectangle>> _requestRegionPicker;

        private ScreenRecorderWindow _activeRecorder;
        private bool _disposed;

        public string Name {
            get { return "录屏"; }
        }

        public event Action StatusChanged;

        public ScreenRecorderModule(
            Icon windowIcon,
            HotkeyManager hotkeyManager,
            AppSettings settings,
            Action<Action<Rectangle>> requestRegionPicker
        ) {
            _windowIcon = windowIcon;
            _hotkeys = hotkeyManager;
            _settings = settings;
            _requestRegionPicker = requestRegionPicker;
        }

        public void Start() {
            if (_disposed) return;

            // 全局可热切换启动热键 + 录屏运行期间动态生效的暂停/停止热键（严格 1 对 1）
            _hotkeys.Register(StartHotkeyId, Name, "区域录屏", DefaultStartBinding, StartRegionPicker);
            _hotkeys.RegisterDynamicGlobal(PauseHotkeyId, Name, "暂停/继续录屏", DefaultPauseBinding);
            _hotkeys.RegisterDynamicGlobal(StopHotkeyId, Name, "停止并保存录屏", DefaultStopBinding);

            RaiseStatusChanged();
        }

        public ToolStripItem[] BuildMenuItems() {
            return new ToolStripItem[0];
        }

        public HotkeyEntry[] GetHotkeyEntries() {
            return new HotkeyEntry[0];
        }

        public string GetStatusText() {
            if (_activeRecorder != null && !_activeRecorder.IsDisposed) {
                return "正在录屏";
            }
            HotkeyInfo info = _hotkeys.GetInfo(StartHotkeyId);
            if (info != null && !info.IsRegistered) {
                return "录屏热键被占用";
            }
            return string.Empty;
        }

        public void StartRegionPicker() {
            if (_disposed) return;
            if (_activeRecorder != null && !_activeRecorder.IsDisposed) {
                _activeRecorder.Activate();
                return;
            }
            if (_requestRegionPicker != null) {
                _requestRegionPicker(StartRecordingRegion);
            }
        }

        public void StartRecordingRegion(Rectangle screenRect) {
            if (_disposed) return;
            if (_activeRecorder != null && !_activeRecorder.IsDisposed) {
                _activeRecorder.Activate();
                return;
            }
            if (screenRect.Width < 16 || screenRect.Height < 16) {
                MessageBox.Show("录屏选区过小（宽高至少 16 像素）。", "PersonalHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var rec = new ScreenRecorderWindow(screenRect, _settings, _hotkeys, _windowIcon);
            rec.FormClosed += (s, e) => {
                if (_activeRecorder == rec) {
                    _activeRecorder = null;
                }
                rec.Dispose();
                RaiseStatusChanged();
            };
            _activeRecorder = rec;
            rec.Show();
            RaiseStatusChanged();
        }

        private void RaiseStatusChanged() {
            var handler = StatusChanged;
            if (handler != null) handler();
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;

            if (_activeRecorder != null && !_activeRecorder.IsDisposed) {
                ScreenRecorderWindow rec = _activeRecorder;
                _activeRecorder = null;
                rec.CancelAndClose();
                if (!rec.IsDisposed) rec.Dispose();
            }
        }
    }
}
