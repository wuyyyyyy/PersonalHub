using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using System.Xml;

namespace PersonalHub.Core.Platform {
    internal static class AutoStartHelper {
        private const string TaskName = "PersonalHub";

        public static bool IsEnabled() {
            try {
                var psi = new ProcessStartInfo {
                    FileName = "schtasks.exe",
                    Arguments = string.Format("/Query /TN \"{0}\" /XML", TaskName),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (Process proc = Process.Start(psi)) {
                    if (proc == null) return false;
                    string xml = proc.StandardOutput.ReadToEnd();
                    proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(5000)) {
                        try { proc.Kill(); } catch { }
                        return false;
                    }
                    if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(xml)) {
                        return false;
                    }
                    return IsTaskXmlEnabled(xml);
                }
            } catch {
                return false;
            }
        }

        private static bool IsTaskXmlEnabled(string xml) {
            try {
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                XmlNodeList settingsNodes = doc.GetElementsByTagName("Settings");
                if (settingsNodes.Count > 0) {
                    foreach (XmlNode child in settingsNodes[0].ChildNodes) {
                        if (string.Equals(child.LocalName, "Enabled", StringComparison.OrdinalIgnoreCase)) {
                            bool enabled;
                            if (bool.TryParse(child.InnerText.Trim(), out enabled)) {
                                return enabled;
                            }
                        }
                    }
                }
                return true;
            } catch {
                return true;
            }
        }

        public static bool SetEnabled(bool enable, out string errorMessage) {
            errorMessage = null;
            if (enable) {
                return RegisterTask(out errorMessage);
            }
            return DeleteTask(out errorMessage);
        }

        private static bool RegisterTask(out string errorMessage) {
            errorMessage = null;
            string tempXml = null;
            try {
                string exePath = Application.ExecutablePath;
                string workDir = Path.GetDirectoryName(exePath);
                string userSid;
                string userName;
                using (WindowsIdentity id = WindowsIdentity.GetCurrent()) {
                    userSid = id.User.Value;
                    userName = id.Name;
                }

                string xml = BuildTaskXml(userSid, userName, exePath, workDir);
                tempXml = Path.Combine(Path.GetTempPath(), "PersonalHub_task_" + Guid.NewGuid().ToString("N") + ".xml");
                File.WriteAllText(tempXml, xml, Encoding.Unicode);

                string args = string.Format("/Create /TN \"{0}\" /XML \"{1}\" /F", TaskName, tempXml);
                return RunSchTasks(args, out errorMessage);
            } catch (Exception ex) {
                errorMessage = ex.Message;
                return false;
            } finally {
                if (tempXml != null) {
                    try {
                        if (File.Exists(tempXml)) File.Delete(tempXml);
                    } catch {
                    }
                }
            }
        }

        private static bool DeleteTask(out string errorMessage) {
            string args = string.Format("/Delete /TN \"{0}\" /F", TaskName);
            bool ok = RunSchTasks(args, out errorMessage);
            if (!ok && !IsEnabled() && errorMessage != null) {
                // 若任务本身已经不存在，视为关闭成功
                return true;
            }
            return ok;
        }

        private static bool RunSchTasks(string arguments, out string errorMessage) {
            errorMessage = null;
            bool isAdmin = AdminHelper.IsRunningAsAdmin();

            try {
                if (isAdmin) {
                    var psi = new ProcessStartInfo {
                        FileName = "schtasks.exe",
                        Arguments = arguments,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    using (Process proc = Process.Start(psi)) {
                        if (proc == null) {
                            errorMessage = "无法启动 schtasks.exe";
                            return false;
                        }
                        string stdout = proc.StandardOutput.ReadToEnd();
                        string stderr = proc.StandardError.ReadToEnd();
                        if (!proc.WaitForExit(10000)) {
                            try { proc.Kill(); } catch { }
                            errorMessage = "执行 schtasks.exe 超时";
                            return false;
                        }
                        if (proc.ExitCode != 0) {
                            string detail = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout.Trim();
                            errorMessage = string.IsNullOrEmpty(detail) ? ("退出码：" + proc.ExitCode) : detail;
                            return false;
                        }
                        return true;
                    }
                } else {
                    var psi = new ProcessStartInfo {
                        FileName = "schtasks.exe",
                        Arguments = arguments,
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process proc = Process.Start(psi)) {
                        if (proc == null) {
                            errorMessage = "无法启动提权进程";
                            return false;
                        }
                        if (!proc.WaitForExit(30000)) {
                            errorMessage = "等待管理员操作超时";
                            return false;
                        }
                        if (proc.ExitCode != 0) {
                            errorMessage = "退出码：" + proc.ExitCode;
                            return false;
                        }
                        return true;
                    }
                }
            } catch (Win32Exception ex) {
                // ERROR_CANCELLED: 用户取消 UAC 弹窗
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

        private static string BuildTaskXml(string userSid, string userName, string exePath, string workDir) {
            return string.Format(
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.3\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo>\r\n" +
                "    <URI>\\{0}</URI>\r\n" +
                "  </RegistrationInfo>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <UserId>{1}</UserId>\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>HighestAvailable</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <IdleSettings>\r\n" +
                "      <Duration>PT10M</Duration>\r\n" +
                "      <WaitTimeout>PT1H</WaitTimeout>\r\n" +
                "      <StopOnIdleEnd>true</StopOnIdleEnd>\r\n" +
                "      <RestartOnIdle>false</RestartOnIdle>\r\n" +
                "    </IdleSettings>\r\n" +
                "    <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>\r\n" +
                "  </Settings>\r\n" +
                "  <Triggers>\r\n" +
                "    <LogonTrigger>\r\n" +
                "      <UserId>{2}</UserId>\r\n" +
                "      <Delay>PT3S</Delay>\r\n" +
                "    </LogonTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec>\r\n" +
                "      <Command>{3}</Command>\r\n" +
                "      <WorkingDirectory>{4}</WorkingDirectory>\r\n" +
                "    </Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n",
                SecurityElement.Escape(TaskName),
                SecurityElement.Escape(userSid),
                SecurityElement.Escape(userName),
                SecurityElement.Escape(exePath),
                SecurityElement.Escape(workDir)
            );
        }
    }
}
