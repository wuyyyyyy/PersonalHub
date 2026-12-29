using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace PersonalHub.Core.Platform {
    internal sealed class IconCacheResult {
        public int DeletedCount { get; set; }
        public int SkippedCount { get; set; }
        public bool ExplorerRestarted { get; set; }
        public bool UsedNonElevatedStart { get; set; }
        public bool HasBlackSquareOverlayRisk { get; set; }
        public string ErrorMessage { get; set; }
    }

    internal static class IconCacheHelper {
        private const string RestartTaskName = "PersonalHub_RestartExplorer";
        private const uint SHCNE_ASSOCCHANGED = 0x08000000;
        private const uint SHCNF_IDLIST = 0x0000;

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public static bool DetectShell32BlankOverlay() {
            try {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons")) {
                    if (key == null) return false;
                    object val = key.GetValue("29");
                    string text = val as string;
                    if (string.IsNullOrEmpty(text)) return false;
                    return text.IndexOf("shell32.dll,-50", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            } catch {
                return false;
            }
        }

        public static IconCacheResult Rebuild() {
            var result = new IconCacheResult();
            result.HasBlackSquareOverlayRisk = DetectShell32BlankOverlay();

            string explorerExe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe"
            );

            try {
                KillAllExplorers(5000);

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                int deleted = 0;
                int skipped = 0;

                DeleteSingleFile(Path.Combine(localAppData, "IconCache.db"), ref deleted, ref skipped);

                string explorerCacheDir = Path.Combine(localAppData, "Microsoft", "Windows", "Explorer");
                DeleteByPattern(explorerCacheDir, "iconcache*", ref deleted, ref skipped);
                DeleteByPattern(explorerCacheDir, "thumbcache*", ref deleted, ref skipped);

                result.DeletedCount = deleted;
                result.SkippedCount = skipped;
            } catch (Exception ex) {
                result.ErrorMessage = ex.Message;
            } finally {
                bool nonElevated;
                result.ExplorerRestarted = StartExplorer(explorerExe, out nonElevated);
                result.UsedNonElevatedStart = nonElevated;
                if (result.ExplorerRestarted) {
                    Thread.Sleep(800);
                    try {
                        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
                    } catch {
                    }
                }
            }

            return result;
        }

        private static void KillAllExplorers(int timeoutMs) {
            RunHidden("taskkill.exe", "/F /IM explorer.exe", timeoutMs);
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs) {
                Process[] procs = Process.GetProcessesByName("explorer");
                bool anyAlive = procs.Length > 0;
                for (int i = 0; i < procs.Length; i++) {
                    procs[i].Dispose();
                }
                if (!anyAlive) break;
                Thread.Sleep(150);
            }
            // 给内核留一点时间释放 cache 文件句柄
            Thread.Sleep(400);
        }

        private static void DeleteByPattern(string directory, string pattern, ref int deleted, ref int skipped) {
            if (!Directory.Exists(directory)) return;
            string[] files;
            try {
                files = Directory.GetFiles(directory, pattern);
            } catch {
                return;
            }
            foreach (string file in files) {
                DeleteSingleFile(file, ref deleted, ref skipped);
            }
        }

        private static void DeleteSingleFile(string path, ref int deleted, ref int skipped) {
            if (!File.Exists(path)) return;
            for (int attempt = 0; attempt < 2; attempt++) {
                try {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                    deleted++;
                    return;
                } catch {
                    if (attempt == 0) {
                        Thread.Sleep(250);
                    }
                }
            }
            skipped++;
        }

        private static bool StartExplorer(string explorerExe, out bool nonElevated) {
            nonElevated = false;
            if (AdminHelper.IsRunningAsAdmin()) {
                // 从管理员进程直接启动 explorer.exe 会导致资源管理器带提权权限运行；
                // 通过临时 Limited 计划任务拉起，保持正常普通用户权限。
                if (TryStartExplorerLimited(explorerExe)) {
                    nonElevated = true;
                    return true;
                }
            }

            try {
                Process p = Process.Start(explorerExe);
                if (p != null) {
                    p.Dispose();
                }
                return true;
            } catch {
                return false;
            }
        }

        private static bool TryStartExplorerLimited(string explorerExe) {
            try {
                string createArgs = string.Format(
                    "/Create /TN \"{0}\" /TR \"{1}\" /SC ONCE /ST 00:00 /RL LIMITED /F",
                    RestartTaskName,
                    explorerExe
                );
                if (RunHidden("schtasks.exe", createArgs, 5000) != 0) {
                    return false;
                }
                int runExit = RunHidden("schtasks.exe", string.Format("/Run /TN \"{0}\"", RestartTaskName), 5000);
                Thread.Sleep(500);
                RunHidden("schtasks.exe", string.Format("/Delete /TN \"{0}\" /F", RestartTaskName), 5000);
                return runExit == 0;
            } catch {
                try {
                    RunHidden("schtasks.exe", string.Format("/Delete /TN \"{0}\" /F", RestartTaskName), 3000);
                } catch {
                }
                return false;
            }
        }

        private static int RunHidden(string fileName, string arguments, int timeoutMs) {
            var psi = new ProcessStartInfo {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (Process proc = Process.Start(psi)) {
                if (proc == null) return -1;
                proc.StandardOutput.ReadToEnd();
                proc.StandardError.ReadToEnd();
                if (!proc.WaitForExit(timeoutMs)) {
                    try { proc.Kill(); } catch { }
                    return -1;
                }
                return proc.ExitCode;
            }
        }
    }
}
