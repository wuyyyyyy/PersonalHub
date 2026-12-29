using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using PersonalHub.Core.Platform;

namespace PersonalHub.Modules.Ocr {
    internal sealed class WeChatOcrInstall {
        public int MajorVersion { get; set; }      // 4 (Weixin + wxocr.dll) 或 3 (WeChat + WeChatOCR.exe)
        public string RuntimeDir { get; set; }     // 包含 mmmojo_64.dll / mmmojo.dll 的版本目录
        public string MojoDllPath { get; set; }    // mmmojo_64.dll / mmmojo.dll 完整路径
        public string TargetExePath { get; set; }  // 4.x 为 Weixin.exe；3.x 为 WeChatOCR.exe
        public string PluginDir { get; set; }      // 4.x 为 wxocr.dll 所在目录
        public string PluginName { get; set; }     // 4.x 为 "wxocr"
    }

    /// <summary>
    /// 可插拔离线 OCR 引擎：通过纯 C# P/Invoke 调用用户本机已安装的 PC 微信离线 OCR 组件
    /// （兼容微信 4.x wxocr.dll 与 3.x WeChatOCR.exe）。
    /// 本项目不包含或分发任何第三方二进制组件；MMMojo 与 Protobuf 消息结构参考了开源社区公开资料
    /// （如 swigger/wechat-ocr、IEEE/QQImpl），仅供个人学习与本地辅助使用。
    /// 每次识别经由短命隔离工作进程（--internal-wxocr）并绑定 Windows Job Object 执行，零常驻、异常自动隔离。
    /// </summary>
    internal sealed class WeChatOcrEngine : IOcrEngine {
        public string CustomWorkerExePath { get; set; }

        public string DisplayName {
            get { return "微信 OCR"; }
        }

        public bool IsAvailable {
            get { return IsInstalled; }
        }

        public string Recognize(Bitmap source) {
            string workerExe = !string.IsNullOrEmpty(CustomWorkerExePath)
                ? CustomWorkerExePath
                : Application.ExecutablePath;
            if (string.IsNullOrEmpty(workerExe) || !File.Exists(workerExe)) {
                throw new FileNotFoundException("找不到 PersonalHub 工作进程可执行文件。");
            }

            string tempPng = Path.Combine(
                Path.GetTempPath(),
                "ph_wxocr_" + Guid.NewGuid().ToString("N") + ".png"
            );

            Process proc = null;
            ChildProcessJob job = null;
            try {
                OcrTextFormatter.SavePngForOcr(source, tempPng, 36);

                var psi = new ProcessStartInfo {
                    FileName = workerExe,
                    Arguments = string.Format("--internal-wxocr \"{0}\"", tempPng),
                    WorkingDirectory = Path.GetDirectoryName(workerExe),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                job = ChildProcessJob.TryCreate();
                proc = new Process { StartInfo = psi };
                proc.ErrorDataReceived += (s, e) => { };
                if (!proc.Start()) {
                    throw new InvalidOperationException("无法启动微信 OCR 隔离工作进程。");
                }
                if (job != null) {
                    job.TryAssign(proc);
                }
                OcrService.TrackProcess(proc);
                proc.BeginErrorReadLine();

                string jsonLine = OcrService.ReadJsonResponseLine(proc.StandardOutput, 18000);
                try { proc.WaitForExit(1500); } catch { }

                if (string.IsNullOrEmpty(jsonLine)) {
                    throw new IOException("微信 OCR 工作进程未返回结果。");
                }
                return ParseWorkerResultJson(jsonLine);
            } finally {
                if (proc != null) {
                    OcrService.UntrackProcess(proc);
                    OcrService.KillProcessSafe(proc);
                }
                if (job != null) {
                    try { job.Dispose(); } catch { }
                }
                if (proc != null) {
                    try { proc.Dispose(); } catch { }
                }
                try {
                    if (File.Exists(tempPng)) File.Delete(tempPng);
                } catch {
                }
            }
        }

        private static string ParseWorkerResultJson(string json) {
            object rootObj = OcrJsonCodec.Parse(json);
            var root = rootObj as Dictionary<string, object>;
            if (root == null) {
                throw new FormatException("微信 OCR 返回了非 JSON 对象。");
            }

            object okObj;
            bool ok = root.TryGetValue("ok", out okObj) && (okObj is bool) && (bool)okObj;
            if (!ok) {
                object errObj;
                string err = (root.TryGetValue("err", out errObj) && errObj != null) ? errObj.ToString() : "unknown";
                throw new InvalidOperationException("微信 OCR 失败：" + err);
            }

            object linesObj;
            if (!root.TryGetValue("lines", out linesObj)) return string.Empty;
            var arr = linesObj as List<object>;
            if (arr == null || arr.Count == 0) return string.Empty;

            var items = new List<OcrTextBox>();
            for (int i = 0; i < arr.Count; i++) {
                var entry = arr[i] as Dictionary<string, object>;
                if (entry == null) continue;

                object textObj;
                if (!entry.TryGetValue("t", out textObj) || textObj == null) continue;
                string text = textObj.ToString();
                if (string.IsNullOrEmpty(text)) continue;

                double x = OcrJsonCodec.GetDouble(entry, "x", 0);
                double y = OcrJsonCodec.GetDouble(entry, "y", i * 20);
                double r = OcrJsonCodec.GetDouble(entry, "r", x);
                double h = Math.Max(8.0, OcrJsonCodec.GetDouble(entry, "h", 16));
                items.Add(new OcrTextBox {
                    X = x,
                    Y = y,
                    Right = Math.Max(x, r),
                    Height = h,
                    Text = text
                });
            }

            return OcrTextFormatter.FormatByVisualRows(items);
        }
        private const int kMMPush = 1;

        private const int kMMUserData = 0;
        private const int kMMReadPush = 1;
        private const int kMMReadPull = 2;
        private const int kMMReadShared = 3;
        private const int kMMRemoteConnect = 4;
        private const int kMMRemoteDisconnect = 5;
        private const int kMMRemoteProcessLaunched = 6;
        private const int kMMRemoteProcessLaunchFailed = 7;
        private const int kMMRemoteMojoError = 8;

        private const int kMMHostProcess = 0;
        private const int kMMExePath = 2;

        private const uint REQ_OCR_3_PUSH = 1;
        private const uint REQ_OCR_4_HAND_SHAKE = 10001;
        private const uint REQ_OCR_4 = 10010;
        private const uint RESP_OCR_4 = 10011;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void InitializeMMMojoFn(int argc, IntPtr argv);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr CreateMMMojoEnvironmentFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void SetMMMojoEnvironmentCallbacksPtrFn(IntPtr env, int type, IntPtr cb);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void SetMMMojoEnvironmentInitParamsIntFn(IntPtr env, int type, int val);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void SetMMMojoEnvironmentInitParamsWStrFn(IntPtr env, int type, [MarshalAs(UnmanagedType.LPWStr)] string val);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void AppendMMSubProcessSwitchNativeFn(
            IntPtr env,
            [MarshalAs(UnmanagedType.LPStr)] string sw,
            [MarshalAs(UnmanagedType.LPWStr)] string val
        );

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void StartMMMojoEnvironmentFn(IntPtr env);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void StopMMMojoEnvironmentFn(IntPtr env);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RemoveMMMojoEnvironmentFn(IntPtr env);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr CreateMMMojoWriteInfoFn(int method, [MarshalAs(UnmanagedType.I1)] bool sync, uint requestId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr GetMMMojoWriteInfoRequestFn(IntPtr writeInfo, UIntPtr dataSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool SendMMMojoWriteInfoFn(IntPtr env, IntPtr writeInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RemoveMMMojoWriteInfoFn(IntPtr writeInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr GetMMMojoReadInfoRequestFn(IntPtr readInfo, out uint dataSize);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void RemoveMMMojoReadInfoFn(IntPtr readInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ReadCallbackFn(uint requestId, IntPtr requestInfo, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ConnectCallbackFn([MarshalAs(UnmanagedType.I1)] bool isConnected, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void VoidCallbackFn(IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void LaunchFailedCallbackFn(int errorCode, IntPtr userData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ErrorCallbackFn(IntPtr errorBuf, int errorSize, IntPtr userData);

        public static bool IsInstalled {
            get {
                WeChatOcrInstall install;
                return TryDetectInstallation(out install);
            }
        }

        public static bool TryDetectInstallation(out WeChatOcrInstall install) {
            install = null;
            if (TryDetectWeChat4(out install)) return true;
            if (TryDetectWeChat3(out install)) return true;
            return false;
        }

        /// <summary>
        /// 短命工作进程入口（PersonalHub.exe --internal-wxocr &lt;imagePath&gt;）。
        /// 输出单行 UTF-8 JSON 至 stdout 后立即通过 Environment.Exit 退出，防止 mmmojo 内部后台线程拖延退出。
        /// </summary>
        public static int RunWorkerMain(string imagePath) {
            int exitCode = 1;
            try {
                if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) {
                    WriteJsonOutput("{\"ok\":false,\"err\":\"image_not_found\"}");
                    exitCode = 2;
                } else {
                    WeChatOcrInstall install;
                    if (!TryDetectInstallation(out install)) {
                        WriteJsonOutput("{\"ok\":false,\"err\":\"wechat_ocr_not_found\"}");
                        exitCode = 3;
                    } else {
                        List<OcrTextBox> lines;
                        string err;
                        if (ExecuteSingleShot(install, Path.GetFullPath(imagePath), out lines, out err)) {
                            WriteJsonOutput(SerializeResultJson(install.MajorVersion, lines));
                            exitCode = 0;
                        } else {
                            WriteJsonOutput("{\"ok\":false,\"err\":\"" + OcrJsonCodec.EscapeString(err ?? "ocr_failed") + "\"}");
                            exitCode = 4;
                        }
                    }
                }
            } catch (Exception ex) {
                try {
                    WriteJsonOutput("{\"ok\":false,\"err\":\"" + OcrJsonCodec.EscapeString(ex.Message) + "\"}");
                } catch {
                }
                exitCode = 5;
            }

            // 必须使用 Environment.Exit 立即结束工作进程，避免 mmmojo_64.dll 内部常驻线程阻止进程退出
            Environment.Exit(exitCode);
            return exitCode;
        }

        private static void WriteJsonOutput(string jsonLine) {
            byte[] bytes = Encoding.UTF8.GetBytes(jsonLine + "\n");
            using (Stream stdout = Console.OpenStandardOutput()) {
                stdout.Write(bytes, 0, bytes.Length);
                stdout.Flush();
            }
        }

        #region Auto-Discovery (WeChat 4.x & 3.x)

        private static bool TryDetectWeChat4(out WeChatOcrInstall install) {
            install = null;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData)) return false;

            string wxOcrDll = FindLatestPluginFile(
                Path.Combine(appData, @"Tencent\xwechat\XPlugin\Plugins\WeChatOcr"),
                "wxocr.dll"
            );
            if (string.IsNullOrEmpty(wxOcrDll)) return false;

            string mojoName = (IntPtr.Size == 8) ? "mmmojo_64.dll" : "mmmojo.dll";
            List<string> roots = CollectWeChat4Roots();
            for (int i = 0; i < roots.Count; i++) {
                string root = roots[i];
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;

                string weixinExe = Path.Combine(root, "Weixin.exe");
                if (!File.Exists(weixinExe)) continue;

                string runtimeDir = FindLatestVersionSubDirContaining(root, mojoName);
                if (string.IsNullOrEmpty(runtimeDir)) continue;

                install = new WeChatOcrInstall {
                    MajorVersion = 4,
                    RuntimeDir = runtimeDir,
                    MojoDllPath = Path.Combine(runtimeDir, mojoName),
                    TargetExePath = weixinExe,
                    PluginDir = Path.GetDirectoryName(wxOcrDll),
                    PluginName = Path.GetFileNameWithoutExtension(wxOcrDll)
                };
                return true;
            }
            return false;
        }

        private static bool TryDetectWeChat3(out WeChatOcrInstall install) {
            install = null;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrEmpty(appData)) return false;

            string ocrExe = FindLatestPluginFile(
                Path.Combine(appData, @"Tencent\WeChat\XPlugin\Plugins\WeChatOCR"),
                "WeChatOCR.exe"
            );
            if (string.IsNullOrEmpty(ocrExe)) return false;

            string mojoName = (IntPtr.Size == 8) ? "mmmojo_64.dll" : "mmmojo.dll";
            List<string> roots = CollectWeChat3Roots();
            for (int i = 0; i < roots.Count; i++) {
                string root = roots[i];
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;

                string runtimeDir = FindLatestVersionSubDirContaining(root, mojoName);
                if (string.IsNullOrEmpty(runtimeDir) && File.Exists(Path.Combine(root, mojoName))) {
                    runtimeDir = root;
                }
                if (string.IsNullOrEmpty(runtimeDir)) continue;

                install = new WeChatOcrInstall {
                    MajorVersion = 3,
                    RuntimeDir = runtimeDir,
                    MojoDllPath = Path.Combine(runtimeDir, mojoName),
                    TargetExePath = ocrExe,
                    PluginDir = Path.GetDirectoryName(ocrExe),
                    PluginName = Path.GetFileNameWithoutExtension(ocrExe)
                };
                return true;
            }
            return false;
        }

        private static List<string> CollectWeChat4Roots() {
            var list = new List<string>();
            AddPathCandidate(list, ReadRegString(Registry.CurrentUser, @"Software\Tencent\Weixin", "InstallPath"));
            AddPathCandidate(list, ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Weixin", "InstallLocation"));
            AddPathCandidate(list, ReadRegString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Weixin", "InstallLocation"));
            AddPathCandidate(list, ExtractDirFromDisplayIcon(ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Weixin", "DisplayIcon")));
            AddPathCandidate(list, ExtractDirFromDisplayIcon(ReadRegString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Weixin", "DisplayIcon")));

            string[] drives = new[] { "C", "D", "E", "F" };
            for (int i = 0; i < drives.Length; i++) {
                AddPathCandidate(list, drives[i] + @":\Program Files\Tencent\Weixin");
                AddPathCandidate(list, drives[i] + @":\Program Files (x86)\Tencent\Weixin");
            }
            return list;
        }

        private static List<string> CollectWeChat3Roots() {
            var list = new List<string>();
            AddPathCandidate(list, ReadRegString(Registry.CurrentUser, @"Software\Tencent\WeChat", "InstallPath"));
            AddPathCandidate(list, ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\WeChat", "InstallLocation"));
            AddPathCandidate(list, ReadRegString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\WeChat", "InstallLocation"));
            AddPathCandidate(list, ExtractDirFromDisplayIcon(ReadRegString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\WeChat", "DisplayIcon")));

            string[] drives = new[] { "C", "D", "E", "F" };
            for (int i = 0; i < drives.Length; i++) {
                AddPathCandidate(list, drives[i] + @":\Program Files\Tencent\WeChat");
                AddPathCandidate(list, drives[i] + @":\Program Files (x86)\Tencent\WeChat");
            }
            return list;
        }

        private static void AddPathCandidate(List<string> list, string raw) {
            if (string.IsNullOrWhiteSpace(raw)) return;
            string cleaned = raw.Trim().Trim('"').TrimEnd('\\', '/');
            if (string.IsNullOrEmpty(cleaned)) return;
            for (int i = 0; i < list.Count; i++) {
                if (string.Equals(list[i], cleaned, StringComparison.OrdinalIgnoreCase)) return;
            }
            list.Add(cleaned);
        }

        private static string ReadRegString(RegistryKey hive, string subKey, string name) {
            try {
                using (RegistryKey key = hive.OpenSubKey(subKey, false)) {
                    if (key == null) return null;
                    object val = key.GetValue(name);
                    return val != null ? val.ToString() : null;
                }
            } catch {
                return null;
            }
        }

        private static string ExtractDirFromDisplayIcon(string displayIcon) {
            if (string.IsNullOrWhiteSpace(displayIcon)) return null;
            string s = displayIcon.Trim();
            int comma = s.IndexOf(',');
            if (comma > 0) s = s.Substring(0, comma);
            s = s.Trim().Trim('"');
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                try { return Path.GetDirectoryName(s); } catch { return null; }
            }
            return null;
        }

        private static string FindLatestPluginFile(string pluginBaseDir, string fileName) {
            if (string.IsNullOrEmpty(pluginBaseDir) || !Directory.Exists(pluginBaseDir)) return null;
            string[] dirs;
            try { dirs = Directory.GetDirectories(pluginBaseDir); } catch { return null; }

            var candidates = new List<KeyValuePair<Version, string>>();
            for (int i = 0; i < dirs.Length; i++) {
                string extracted = Path.Combine(Path.Combine(dirs[i], "extracted"), fileName);
                if (!File.Exists(extracted)) continue;
                Version v = ParseLooseVersion(Path.GetFileName(dirs[i]));
                candidates.Add(new KeyValuePair<Version, string>(v, extracted));
            }
            if (candidates.Count == 0) return null;
            candidates.Sort((a, b) => b.Key.CompareTo(a.Key));
            return candidates[0].Value;
        }

        private static string FindLatestVersionSubDirContaining(string rootDir, string requiredFile) {
            string[] dirs;
            try { dirs = Directory.GetDirectories(rootDir); } catch { return null; }

            var candidates = new List<KeyValuePair<Version, string>>();
            for (int i = 0; i < dirs.Length; i++) {
                string fullFile = Path.Combine(dirs[i], requiredFile);
                if (!File.Exists(fullFile)) continue;
                Version v = ParseLooseVersion(Path.GetFileName(dirs[i]));
                candidates.Add(new KeyValuePair<Version, string>(v, dirs[i]));
            }
            if (candidates.Count == 0) return null;
            candidates.Sort((a, b) => b.Key.CompareTo(a.Key));
            return candidates[0].Value;
        }

        private static Version ParseLooseVersion(string folderName) {
            if (string.IsNullOrWhiteSpace(folderName)) return new Version(0, 0, 0, 0);
            string s = folderName.Trim().Trim('[', ']');
            string[] parts = s.Split('.');
            int[] nums = new int[4];
            for (int i = 0; i < parts.Length && i < 4; i++) {
                int v;
                if (int.TryParse(parts[i], out v) && v >= 0) {
                    nums[i] = v;
                }
            }
            return new Version(nums[0], nums[1], nums[2], nums[3]);
        }

        #endregion

        #region MMMojo Native Execution

        private static T GetExport<T>(IntPtr mod, string name) where T : class {
            IntPtr p = GetProcAddress(mod, name);
            if (p == IntPtr.Zero) {
                throw new EntryPointNotFoundException("mmmojo missing export: " + name);
            }
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }

        private static bool ExecuteSingleShot(
            WeChatOcrInstall install,
            string fullImagePath,
            out List<OcrTextBox> resultLines,
            out string error
        ) {
            resultLines = new List<OcrTextBox>();
            error = null;

            IntPtr mod = LoadLibraryW(install.MojoDllPath);
            if (mod == IntPtr.Zero) {
                error = "LoadLibrary failed: " + Marshal.GetLastWin32Error();
                return false;
            }

            var initMojo = GetExport<InitializeMMMojoFn>(mod, "InitializeMMMojo");
            var createEnv = GetExport<CreateMMMojoEnvironmentFn>(mod, "CreateMMMojoEnvironment");
            var setCb = GetExport<SetMMMojoEnvironmentCallbacksPtrFn>(mod, "SetMMMojoEnvironmentCallbacks");
            var setParamInt = GetExport<SetMMMojoEnvironmentInitParamsIntFn>(mod, "SetMMMojoEnvironmentInitParams");
            var setParamStr = GetExport<SetMMMojoEnvironmentInitParamsWStrFn>(mod, "SetMMMojoEnvironmentInitParams");
            var appendSwitch = GetExport<AppendMMSubProcessSwitchNativeFn>(mod, "AppendMMSubProcessSwitchNative");
            var startEnv = GetExport<StartMMMojoEnvironmentFn>(mod, "StartMMMojoEnvironment");
            var stopEnv = GetExport<StopMMMojoEnvironmentFn>(mod, "StopMMMojoEnvironment");
            var removeEnv = GetExport<RemoveMMMojoEnvironmentFn>(mod, "RemoveMMMojoEnvironment");
            var createWrite = GetExport<CreateMMMojoWriteInfoFn>(mod, "CreateMMMojoWriteInfo");
            var getWriteReq = GetExport<GetMMMojoWriteInfoRequestFn>(mod, "GetMMMojoWriteInfoRequest");
            var sendWrite = GetExport<SendMMMojoWriteInfoFn>(mod, "SendMMMojoWriteInfo");
            var removeWrite = GetExport<RemoveMMMojoWriteInfoFn>(mod, "RemoveMMMojoWriteInfo");
            var getReadReq = GetExport<GetMMMojoReadInfoRequestFn>(mod, "GetMMMojoReadInfoRequest");
            var removeRead = GetExport<RemoveMMMojoReadInfoFn>(mod, "RemoveMMMojoReadInfo");

            var readyEv = new ManualResetEventSlim(false);
            var doneEv = new ManualResetEventSlim(false);
            bool handshakeOk = false;
            bool ocrOk = false;
            int ocrErrCode = 0;
            List<OcrTextBox> parsedLines = null;
            string remoteErr = null;
            bool isWx4 = install.MajorVersion >= 4;

            ReadCallbackFn onReadPush = (reqId, readInfo, ud) => {
                uint sz;
                IntPtr p = getReadReq(readInfo, out sz);
                byte[] data = new byte[sz];
                if (sz > 0 && p != IntPtr.Zero) {
                    Marshal.Copy(p, data, 0, (int)sz);
                }
                removeRead(readInfo);

                if (isWx4) {
                    if (reqId == REQ_OCR_4_HAND_SHAKE) {
                        handshakeOk = ParseWx4Handshake(data);
                        readyEv.Set();
                    } else if (reqId == RESP_OCR_4) {
                        ulong tid;
                        int ec;
                        parsedLines = ParseWx4Response(data, out tid, out ec);
                        ocrErrCode = ec;
                        ocrOk = (ec == 0);
                        doneEv.Set();
                    }
                } else {
                    if (reqId == REQ_OCR_3_PUSH) {
                        int msgType;
                        ulong tid;
                        int ec;
                        List<OcrTextBox> lines3 = ParseWx3Response(data, out msgType, out tid, out ec);
                        if (msgType == 1) {
                            handshakeOk = (ec == 0);
                            readyEv.Set();
                        } else if (msgType == 0) {
                            parsedLines = lines3;
                            ocrErrCode = ec;
                            ocrOk = (ec == 0);
                            doneEv.Set();
                        }
                    }
                }
            };
            ReadCallbackFn onReadPull = (reqId, readInfo, ud) => { removeRead(readInfo); };
            ReadCallbackFn onReadShared = (reqId, readInfo, ud) => { removeRead(readInfo); };
            ConnectCallbackFn onConnect = (connected, ud) => {
                if (!connected) {
                    remoteErr = "remote_connect_failed";
                    readyEv.Set();
                }
            };
            VoidCallbackFn onDisconnect = ud => {
                if (!readyEv.IsSet) readyEv.Set();
                if (!doneEv.IsSet) doneEv.Set();
            };
            VoidCallbackFn onLaunched = ud => { };
            LaunchFailedCallbackFn onLaunchFailed = (ec, ud) => {
                remoteErr = "launch_failed_" + ec;
                readyEv.Set();
            };
            ErrorCallbackFn onError = (buf, sz, ud) => {
                if (buf != IntPtr.Zero && sz > 0) {
                    remoteErr = Marshal.PtrToStringAnsi(buf, sz);
                }
            };

            initMojo(0, IntPtr.Zero);
            IntPtr env = createEnv();
            if (env == IntPtr.Zero) {
                error = "CreateMMMojoEnvironment returned null";
                return false;
            }

            try {
                setCb(env, kMMUserData, IntPtr.Zero);
                setCb(env, kMMReadPush, Marshal.GetFunctionPointerForDelegate(onReadPush));
                setCb(env, kMMReadPull, Marshal.GetFunctionPointerForDelegate(onReadPull));
                setCb(env, kMMReadShared, Marshal.GetFunctionPointerForDelegate(onReadShared));
                setCb(env, kMMRemoteConnect, Marshal.GetFunctionPointerForDelegate(onConnect));
                setCb(env, kMMRemoteDisconnect, Marshal.GetFunctionPointerForDelegate(onDisconnect));
                setCb(env, kMMRemoteProcessLaunched, Marshal.GetFunctionPointerForDelegate(onLaunched));
                setCb(env, kMMRemoteProcessLaunchFailed, Marshal.GetFunctionPointerForDelegate(onLaunchFailed));
                setCb(env, kMMRemoteMojoError, Marshal.GetFunctionPointerForDelegate(onError));

                setParamInt(env, kMMHostProcess, 1);
                setParamStr(env, kMMExePath, install.TargetExePath);

                appendSwitch(env, "no-sandbox", string.Empty);
                appendSwitch(env, "user-lib-dir", install.RuntimeDir);
                if (isWx4) {
                    appendSwitch(env, "type", install.PluginName);
                    appendSwitch(env, "app-path", install.PluginDir);
                }

                startEnv(env);

                if (!readyEv.Wait(8000) || !handshakeOk) {
                    error = remoteErr ?? "handshake_timeout_or_unsupported";
                    return false;
                }

                byte[] reqPb = isWx4
                    ? EncodeWx4Request(2, fullImagePath)
                    : EncodeWx3Request(2, fullImagePath);
                uint sendReqId = isWx4 ? REQ_OCR_4 : REQ_OCR_3_PUSH;

                IntPtr writeInfo = createWrite(kMMPush, false, sendReqId);
                if (writeInfo == IntPtr.Zero) {
                    error = "CreateMMMojoWriteInfo returned null";
                    return false;
                }
                IntPtr reqPtr = getWriteReq(writeInfo, (UIntPtr)reqPb.Length);
                if (reqPtr == IntPtr.Zero) {
                    removeWrite(writeInfo);
                    error = "GetMMMojoWriteInfoRequest returned null";
                    return false;
                }
                Marshal.Copy(reqPb, 0, reqPtr, reqPb.Length);
                if (!sendWrite(env, writeInfo)) {
                    error = "SendMMMojoWriteInfo failed";
                    return false;
                }

                if (!doneEv.Wait(15000)) {
                    error = "ocr_response_timeout";
                    return false;
                }
                if (!ocrOk) {
                    error = "ocr_errcode_" + ocrErrCode;
                    return false;
                }

                if (parsedLines != null) {
                    resultLines = parsedLines;
                }
                return true;
            } finally {
                try { stopEnv(env); } catch { }
                try { removeEnv(env); } catch { }
                readyEv.Dispose();
                doneEv.Dispose();
                GC.KeepAlive(onReadPush);
                GC.KeepAlive(onReadPull);
                GC.KeepAlive(onReadShared);
                GC.KeepAlive(onConnect);
                GC.KeepAlive(onDisconnect);
                GC.KeepAlive(onLaunched);
                GC.KeepAlive(onLaunchFailed);
                GC.KeepAlive(onError);
            }
        }

        #endregion

        #region Minimal Protobuf Wire Codec (WX4 & WX3)

        private static void WriteVarint(MemoryStream ms, ulong v) {
            while (v >= 0x80) {
                ms.WriteByte((byte)((v & 0x7F) | 0x80));
                v >>= 7;
            }
            ms.WriteByte((byte)v);
        }

        private static void WriteTag(MemoryStream ms, int fieldNum, int wireType) {
            WriteVarint(ms, (ulong)((fieldNum << 3) | wireType));
        }

        private static void WriteBytesField(MemoryStream ms, int fieldNum, byte[] data) {
            WriteTag(ms, fieldNum, 2);
            WriteVarint(ms, (ulong)data.Length);
            ms.Write(data, 0, data.Length);
        }

        private static byte[] EncodeWx4Request(ulong taskId, string fullImgPath) {
            // wx4.ReqType: t1=true (OCR), t2=false (skip extra detect), t3=false
            byte[] rtBytes;
            using (var rt = new MemoryStream()) {
                WriteTag(rt, 1, 0); WriteVarint(rt, 1);
                WriteTag(rt, 2, 0); WriteVarint(rt, 0);
                WriteTag(rt, 3, 0); WriteVarint(rt, 0);
                rtBytes = rt.ToArray();
            }
            using (var ms = new MemoryStream()) {
                WriteTag(ms, 1, 0); WriteVarint(ms, taskId);
                WriteBytesField(ms, 2, Encoding.UTF8.GetBytes(fullImgPath));
                WriteBytesField(ms, 6, rtBytes);
                return ms.ToArray();
            }
        }

        private static byte[] EncodeWx3Request(ulong taskId, string fullImgPath) {
            // wx3.OcrInputBuffer: field 1 = pic_path
            byte[] inputBytes;
            using (var inp = new MemoryStream()) {
                WriteBytesField(inp, 1, Encoding.UTF8.GetBytes(fullImgPath));
                inputBytes = inp.ToArray();
            }
            // wx3.OcrRequest: field 1 = type(0), field 2 = task_id, field 3 = input
            using (var ms = new MemoryStream()) {
                WriteTag(ms, 1, 0); WriteVarint(ms, 0);
                WriteTag(ms, 2, 0); WriteVarint(ms, taskId);
                WriteBytesField(ms, 3, inputBytes);
                return ms.ToArray();
            }
        }

        private static ulong ReadVarint(byte[] buf, ref int pos, int end) {
            ulong val = 0;
            int shift = 0;
            while (pos < end) {
                byte b = buf[pos++];
                val |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            return val;
        }

        private static void SkipField(byte[] buf, ref int pos, int end, int wireType) {
            if (wireType == 0) {
                ReadVarint(buf, ref pos, end);
            } else if (wireType == 1) {
                pos = Math.Min(end, pos + 8);
            } else if (wireType == 2) {
                int len = (int)ReadVarint(buf, ref pos, end);
                if (len < 0) len = 0;
                pos = Math.Min(end, pos + len);
            } else if (wireType == 5) {
                pos = Math.Min(end, pos + 4);
            } else {
                pos = end;
            }
        }

        private static float ReadFloat(byte[] buf, ref int pos, int end) {
            if (pos + 4 > end) {
                pos = end;
                return 0f;
            }
            float f = BitConverter.ToSingle(buf, pos);
            pos += 4;
            return f;
        }

        private static bool ParseWx4Handshake(byte[] buf) {
            int pos = 0;
            int end = buf.Length;
            bool supported = false;
            while (pos < end) {
                ulong tag = ReadVarint(buf, ref pos, end);
                int fn = (int)(tag >> 3);
                int wt = (int)(tag & 7);
                if (fn == 1 && wt == 0) {
                    supported = ReadVarint(buf, ref pos, end) != 0;
                } else {
                    SkipField(buf, ref pos, end, wt);
                }
            }
            return supported;
        }

        private static List<OcrTextBox> ParseWx4Response(byte[] buf, out ulong taskId, out int errCode) {
            taskId = 0;
            errCode = 0;
            var lines = new List<OcrTextBox>();
            int pos = 0;
            int end = buf.Length;
            while (pos < end) {
                ulong tag = ReadVarint(buf, ref pos, end);
                int fn = (int)(tag >> 3);
                int wt = (int)(tag & 7);
                if (fn == 1 && wt == 0) {
                    taskId = ReadVarint(buf, ref pos, end);
                } else if (fn == 2 && wt == 0) {
                    errCode = (int)ReadVarint(buf, ref pos, end);
                } else if (fn == 3 && wt == 2) {
                    int len = (int)ReadVarint(buf, ref pos, end);
                    int subEnd = Math.Min(end, pos + Math.Max(0, len));
                    ParseResultInfo(buf, pos, subEnd, 3, lines);
                    pos = subEnd;
                } else {
                    SkipField(buf, ref pos, end, wt);
                }
            }
            return lines;
        }

        private static List<OcrTextBox> ParseWx3Response(byte[] buf, out int msgType, out ulong taskId, out int errCode) {
            msgType = 0;
            taskId = 0;
            errCode = 0;
            var lines = new List<OcrTextBox>();
            int pos = 0;
            int end = buf.Length;
            while (pos < end) {
                ulong tag = ReadVarint(buf, ref pos, end);
                int fn = (int)(tag >> 3);
                int wt = (int)(tag & 7);
                if (fn == 1 && wt == 0) {
                    msgType = (int)ReadVarint(buf, ref pos, end);
                } else if (fn == 2 && wt == 0) {
                    taskId = ReadVarint(buf, ref pos, end);
                } else if (fn == 3 && wt == 0) {
                    errCode = (int)ReadVarint(buf, ref pos, end);
                } else if (fn == 4 && wt == 2) {
                    int len = (int)ReadVarint(buf, ref pos, end);
                    int subEnd = Math.Min(end, pos + Math.Max(0, len));
                    ParseResultInfo(buf, pos, subEnd, 1, lines);
                    pos = subEnd;
                } else {
                    SkipField(buf, ref pos, end, wt);
                }
            }
            return lines;
        }

        private static void ParseResultInfo(byte[] buf, int start, int end, int linesFieldNum, List<OcrTextBox> output) {
            int pos = start;
            while (pos < end) {
                ulong tag = ReadVarint(buf, ref pos, end);
                int fn = (int)(tag >> 3);
                int wt = (int)(tag & 7);
                if (fn == linesFieldNum && wt == 2) {
                    int len = (int)ReadVarint(buf, ref pos, end);
                    int lineEnd = Math.Min(end, pos + Math.Max(0, len));
                    OcrTextBox line = ParseCommonLine(buf, pos, lineEnd);
                    pos = lineEnd;
                    if (line != null && !string.IsNullOrEmpty(line.Text)) {
                        output.Add(line);
                    }
                } else {
                    SkipField(buf, ref pos, end, wt);
                }
            }
        }

        private static OcrTextBox ParseCommonLine(byte[] buf, int start, int end) {
            string text = string.Empty;
            float left = 0f, top = 0f, right = 0f, bottom = 0f;
            int pos = start;
            while (pos < end) {
                ulong tag = ReadVarint(buf, ref pos, end);
                int fn = (int)(tag >> 3);
                int wt = (int)(tag & 7);
                if (fn == 2 && wt == 2) {
                    int len = (int)ReadVarint(buf, ref pos, end);
                    int textEnd = Math.Min(end, pos + Math.Max(0, len));
                    text = Encoding.UTF8.GetString(buf, pos, textEnd - pos);
                    pos = textEnd;
                } else if (fn == 5 && wt == 5) {
                    left = ReadFloat(buf, ref pos, end);
                } else if (fn == 6 && wt == 5) {
                    top = ReadFloat(buf, ref pos, end);
                } else if (fn == 7 && wt == 5) {
                    right = ReadFloat(buf, ref pos, end);
                } else if (fn == 8 && wt == 5) {
                    bottom = ReadFloat(buf, ref pos, end);
                } else {
                    SkipField(buf, ref pos, end, wt);
                }
            }
            return new OcrTextBox {
                X = left,
                Y = top,
                Right = Math.Max(left, right),
                Height = Math.Max(8.0, bottom - top),
                Text = text
            };
        }

        #endregion

        #region Minimal JSON Serializer

        private static string SerializeResultJson(int majorVersion, List<OcrTextBox> lines) {
            var sb = new StringBuilder();
            sb.Append("{\"ok\":true,\"ver\":");
            sb.Append(majorVersion.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"lines\":[");
            if (lines != null) {
                for (int i = 0; i < lines.Count; i++) {
                    if (i > 0) sb.Append(',');
                    OcrTextBox ln = lines[i];
                    sb.Append("{\"x\":");
                    sb.Append(ln.X.ToString("0.##", CultureInfo.InvariantCulture));
                    sb.Append(",\"y\":");
                    sb.Append(ln.Y.ToString("0.##", CultureInfo.InvariantCulture));
                    sb.Append(",\"r\":");
                    sb.Append(ln.Right.ToString("0.##", CultureInfo.InvariantCulture));
                    sb.Append(",\"h\":");
                    sb.Append(ln.Height.ToString("0.##", CultureInfo.InvariantCulture));
                    sb.Append(",\"t\":\"");
                    sb.Append(OcrJsonCodec.EscapeString(ln.Text));
                    sb.Append("\"}");
                }
            }
            sb.Append("]}");
            return sb.ToString();
        }

        #endregion
    }
}
