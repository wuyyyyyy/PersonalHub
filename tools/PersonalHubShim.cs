using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace PersonalHubShim {
    /// <summary>
    /// Zero-console CLI forwarder so users can place a compiled PersonalHub.exe shim on PATH
    /// without exposing rebuild.bat or the entire PersonalHub directory on PATH.
    /// Target lookup priority:
    /// 1. Environment variable PERSONALHUB_EXE
    /// 2. Sibling file "PersonalHub.target.txt" (single line pointing to PersonalHub.exe)
    /// 3. Relative sibling layout "..\PersonalHub\PersonalHub.exe"
    /// </summary>
    internal static class Program {
        [STAThread]
        private static int Main() {
            string targetExe = ResolveTargetExe();
            if (string.IsNullOrEmpty(targetExe) || !File.Exists(targetExe)) {
                return 1;
            }

            string rawArgs = ExtractArguments(Environment.CommandLine);
            var psi = new ProcessStartInfo {
                FileName = targetExe,
                Arguments = rawArgs,
                UseShellExecute = false
            };

            try {
                using (Process proc = Process.Start(psi)) {
                    if (proc == null) return 1;
                    if (string.IsNullOrWhiteSpace(rawArgs)) {
                        return 0;
                    }
                    proc.WaitForExit();
                    return proc.ExitCode;
                }
            } catch {
                return 1;
            }
        }

        private static string ResolveTargetExe() {
            string fromEnv = Environment.GetEnvironmentVariable("PERSONALHUB_EXE");
            if (!string.IsNullOrWhiteSpace(fromEnv)) {
                return fromEnv.Trim().Trim('"');
            }

            string shimDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            if (!string.IsNullOrEmpty(shimDir)) {
                string cfgFile = Path.Combine(shimDir, "PersonalHub.target.txt");
                if (File.Exists(cfgFile)) {
                    try {
                        string line = File.ReadAllText(cfgFile).Trim().Trim('"');
                        if (!string.IsNullOrEmpty(line)) return line;
                    } catch {
                    }
                }

                string relative = Path.GetFullPath(Path.Combine(shimDir, @"..\PersonalHub\PersonalHub.exe"));
                if (File.Exists(relative)) return relative;
            }

            return null;
        }

        private static string ExtractArguments(string cmdLine) {
            if (string.IsNullOrEmpty(cmdLine)) return string.Empty;
            int i = 0;
            if (cmdLine[0] == '"') {
                i = cmdLine.IndexOf('"', 1);
                if (i < 0) return string.Empty;
                i++;
            } else {
                while (i < cmdLine.Length && !char.IsWhiteSpace(cmdLine[i])) i++;
            }
            while (i < cmdLine.Length && char.IsWhiteSpace(cmdLine[i])) i++;
            return i < cmdLine.Length ? cmdLine.Substring(i) : string.Empty;
        }
    }
}
