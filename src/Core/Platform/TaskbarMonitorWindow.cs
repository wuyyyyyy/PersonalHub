using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PersonalHub.Core.Platform {
    /// <summary>
    /// 隐藏顶层消息窗口：用于绕开管理员权限下的 UIPI 限制并接收 explorer.exe 广播的 TaskbarCreated 消息。
    /// 注意：不能使用 HWND_MESSAGE 消息窗口，因为 HWND_BROADCAST 只会投递给顶层窗口。
    /// </summary>
    internal sealed class TaskbarMonitorWindow : NativeWindow, IDisposable {
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const uint MSGFLT_ADD = 1;
        private const uint MSGFLT_ALLOW = 1;

        private readonly uint _wmTaskbarCreated;
        private readonly Action _onTaskbarCreated;
        private bool _disposed;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilter(uint message, uint dwFlag);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hWnd, uint msg, uint action, IntPtr changeInfo);

        public uint TaskbarCreatedMessage {
            get { return _wmTaskbarCreated; }
        }

        public static uint AllowProcessWideTaskbarCreated() {
            uint msg = 0;
            try {
                msg = RegisterWindowMessage("TaskbarCreated");
                if (msg != 0) {
                    ChangeWindowMessageFilter(msg, MSGFLT_ADD);
                }
            } catch {
            }
            return msg;
        }

        public TaskbarMonitorWindow(Action onTaskbarCreated) {
            _onTaskbarCreated = onTaskbarCreated;
            _wmTaskbarCreated = AllowProcessWideTaskbarCreated();

            var cp = new CreateParams {
                Caption = "PersonalHub_TaskbarMonitor",
                Style = WS_POPUP,
                ExStyle = WS_EX_TOOLWINDOW,
                X = 0,
                Y = 0,
                Width = 0,
                Height = 0,
                Parent = IntPtr.Zero
            };
            CreateHandle(cp);

            if (_wmTaskbarCreated != 0 && Handle != IntPtr.Zero) {
                try {
                    ChangeWindowMessageFilterEx(Handle, _wmTaskbarCreated, MSGFLT_ALLOW, IntPtr.Zero);
                } catch {
                }
            }
        }

        protected override void WndProc(ref Message m) {
            if (!_disposed && _wmTaskbarCreated != 0 && m.Msg == (int)_wmTaskbarCreated) {
                Action handler = _onTaskbarCreated;
                if (handler != null) {
                    handler();
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            if (Handle != IntPtr.Zero) {
                try { DestroyHandle(); } catch { }
            }
        }
    }
}
