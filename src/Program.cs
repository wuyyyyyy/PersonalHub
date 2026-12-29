using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using PersonalHub.Core.Platform;
using PersonalHub.Modules.Alerts;
using PersonalHub.Modules.Ocr;
using PersonalHub.Shell;

namespace PersonalHub {
    internal static class Program {
        private const string MutexName = @"Local\PersonalHub_SingleInstance";
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private static void EnableDpiAwareness() {
            try {
                if (SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)) {
                    return;
                }
            } catch {
                // 旧版系统不支持 PerMonitorV2，回退到传统 DPI 感知
            }
            try {
                SetProcessDPIAware();
            } catch {
            }
        }

        [STAThread]
        private static int Main(string[] args) {
            // 内部短命 OCR 工作进程模式：跳过单实例互斥体与 WinForms 初始化，零常驻、崩溃隔离
            if (args != null && args.Length >= 2 &&
                string.Equals(args[0], "--internal-wxocr", StringComparison.OrdinalIgnoreCase)) {
                return WeChatOcrEngine.RunWorkerMain(args[1]);
            }

            if (args != null && args.Length > 0) {
                int cliExit;
                int waitPid;
                if (TryHandleCli(args, out cliExit, out waitPid)) {
                    return cliExit;
                }
                if (waitPid > 0) {
                    AdminHelper.WaitForProcessExit(waitPid, 5000);
                }
            }

            EnableDpiAwareness();

            bool createdNew;
            using (var mutex = new Mutex(true, MutexName, out createdNew)) {
                if (!createdNew) {
                    MessageBox.Show(
                        "PersonalHub 已经在系统托盘中运行了。",
                        "PersonalHub",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                try {
                    Application.Run(new TrayApp());
                    return 0;
                } catch (Exception ex) {
                    MessageBox.Show(ex.Message, "PersonalHub 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }
        }

        private static bool TryHandleCli(string[] args, out int exitCode, out int waitPid) {
            exitCode = 0;
            waitPid = 0;

            bool hasAlert = false;
            bool hasClear = false;
            bool hasPing = false;
            string alertMessage = null;
            string source = string.Empty;

            for (int i = 0; i < args.Length; i++) {
                string arg = args[i];
                if (arg == null) continue;

                string key;
                string inlineVal;
                SplitArg(arg, out key, out inlineVal);
                string lower = key.ToLowerInvariant();

                if (lower == "--alert") {
                    hasAlert = true;
                    alertMessage = inlineVal;
                    if (alertMessage == null && i + 1 < args.Length) {
                        alertMessage = args[++i];
                    }
                } else if (lower == "--source") {
                    source = inlineVal;
                    if (source == null && i + 1 < args.Length) {
                        source = args[++i];
                    }
                } else if (lower == "--clear") {
                    hasClear = true;
                } else if (lower == "--ping") {
                    hasPing = true;
                } else if (lower == "--wait-pid") {
                    string val = inlineVal;
                    if (val == null && i + 1 < args.Length) {
                        val = args[++i];
                    }
                    int parsed;
                    if (!int.TryParse(val, out parsed) || parsed <= 0) {
                        exitCode = 2;
                        return true;
                    }
                    waitPid = parsed;
                } else {
                    exitCode = 2;
                    return true;
                }
            }

            int actionCount = (hasAlert ? 1 : 0) + (hasClear ? 1 : 0) + (hasPing ? 1 : 0);
            if (actionCount > 1) {
                exitCode = 2;
                return true;
            }
            if (hasAlert) {
                if (string.IsNullOrWhiteSpace(alertMessage)) {
                    exitCode = 2;
                    return true;
                }
                exitCode = AlertService.SendCommand(IpcProtocol.CmdAlert, source, alertMessage, 1500);
                return true;
            }
            if (hasClear) {
                exitCode = AlertService.SendCommand(IpcProtocol.CmdClear, string.Empty, string.Empty, 1500);
                return true;
            }
            if (hasPing) {
                exitCode = AlertService.SendCommand(IpcProtocol.CmdPing, string.Empty, string.Empty, 1000);
                return true;
            }

            return false;
        }

        private static void SplitArg(string arg, out string key, out string inlineVal) {
            int eq = arg.IndexOf('=');
            if (eq > 0) {
                key = arg.Substring(0, eq);
                inlineVal = arg.Substring(eq + 1);
            } else {
                key = arg;
                inlineVal = null;
            }
        }
    }
}
