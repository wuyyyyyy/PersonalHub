using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows.Forms;

namespace PersonalHub.Core.Platform {
    internal static class AdminHelper {
        public static bool IsRunningAsAdmin() {
            try {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) {
                    var principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            } catch {
                return false;
            }
        }

        public static bool TryRestartAsAdmin(int currentPid, out string errorMessage) {
            return TryRestartAsAdmin(currentPid, true, out errorMessage);
        }

        public static bool TryRestartAsAdmin(int currentPid, bool suppressAutoElevate, out string errorMessage) {
            errorMessage = null;
            string exePath = Application.ExecutablePath;
            string args = suppressAutoElevate
                ? string.Format("--wait-pid {0} --no-elevate", currentPid)
                : ("--wait-pid " + currentPid);
            var psi = new ProcessStartInfo {
                FileName = exePath,
                Arguments = args,
                WorkingDirectory = Path.GetDirectoryName(exePath),
                UseShellExecute = true,
                Verb = "runas"
            };
            try {
                Process started = Process.Start(psi);
                if (started != null) {
                    started.Dispose();
                }
                return true;
            } catch (Win32Exception ex) {
                // ERROR_CANCELLED: 用户取消了 UAC 确认弹窗，保留当前实例继续运行
                if (ex.NativeErrorCode == 1223) {
                    return false;
                }
                errorMessage = ex.Message;
                return false;
            } catch (Exception ex) {
                errorMessage = ex.Message;
                return false;
            }
        }

        public static void WaitForProcessExit(int pid, int timeoutMs) {
            if (pid <= 0) return;
            try {
                using (Process proc = Process.GetProcessById(pid)) {
                    if (!proc.HasExited) {
                        proc.WaitForExit(timeoutMs);
                    }
                }
            } catch {
                // 原进程可能已提前退出或不可访问，忽略即可
            }
        }
    }
}
