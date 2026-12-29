using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using PersonalHub.Core;

namespace PersonalHub.Modules.Ocr {
    /// <summary>
    /// 离线 OCR 统一调度器：按用户配置的引擎模式执行三级回退（微信 OCR → RapidOCR → Windows OCR），
    /// 并集中管理所有短命子进程的生命周期回收。
    /// </summary>
    internal static class OcrService {
        private static readonly object ActiveProcsLock = new object();
        private static readonly HashSet<Process> ActiveOcrProcs = new HashSet<Process>();

        private static readonly WeChatOcrEngine WeChatEngine = new WeChatOcrEngine();
        private static readonly RapidOcrEngine RapidEngine = new RapidOcrEngine();
        private static readonly WindowsOcrEngine WindowsEngine = new WindowsOcrEngine();

        private static OcrEngineMode _engineMode = OcrEngineMode.Auto;

        public static OcrEngineMode EngineMode {
            get { return _engineMode; }
            set { _engineMode = value; }
        }

        public static string CustomOcrDir {
            get { return RapidEngine.CustomOcrDir; }
            set {
                if (!string.Equals(RapidEngine.CustomOcrDir, value, StringComparison.OrdinalIgnoreCase)) {
                    Shutdown();
                    RapidEngine.CustomOcrDir = value;
                }
            }
        }

        public static string CustomWorkerExePath {
            get { return WeChatEngine.CustomWorkerExePath; }
            set { WeChatEngine.CustomWorkerExePath = value; }
        }

        public static bool IsWeChatOcrInstalled {
            get { return WeChatEngine.IsAvailable; }
        }

        public static bool IsRapidOcrInstalled {
            get { return RapidEngine.IsAvailable; }
        }

        public static Task<OcrOutput> RecognizeAsync(Bitmap source) {
            Bitmap copy = (Bitmap)source.Clone();
            return Task.Run(() => {
                using (copy) {
                    return RecognizeInternal(copy);
                }
            });
        }

        public static void Shutdown() {
            Process[] snapshot;
            lock (ActiveProcsLock) {
                if (ActiveOcrProcs.Count == 0) return;
                snapshot = new Process[ActiveOcrProcs.Count];
                ActiveOcrProcs.CopyTo(snapshot);
                ActiveOcrProcs.Clear();
            }
            for (int i = 0; i < snapshot.Length; i++) {
                KillProcessSafe(snapshot[i]);
            }
        }

        internal static void TrackProcess(Process proc) {
            if (proc == null) return;
            lock (ActiveProcsLock) {
                ActiveOcrProcs.Add(proc);
            }
        }

        internal static void UntrackProcess(Process proc) {
            if (proc == null) return;
            lock (ActiveProcsLock) {
                ActiveOcrProcs.Remove(proc);
            }
        }

        internal static void KillProcessSafe(Process proc) {
            if (proc == null) return;
            try {
                if (!proc.HasExited) {
                    proc.Kill();
                    proc.WaitForExit(1500);
                }
            } catch {
            }
        }

        internal static string ReadJsonResponseLine(StreamReader reader, int timeoutMs) {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline) {
                int remain = (int)Math.Max(100, (deadline - DateTime.UtcNow).TotalMilliseconds);
                string line = ReadLineWithTimeout(reader, remain);
                if (line == null) return null;
                string trimmed = line.Trim();
                if (trimmed.StartsWith("{")) {
                    return trimmed;
                }
            }
            return null;
        }

        internal static string ReadLineWithTimeout(StreamReader reader, int timeoutMs) {
            Task<string> task = reader.ReadLineAsync();
            if (!task.Wait(timeoutMs)) {
                throw new TimeoutException("OCR 引擎响应超时。");
            }
            return task.Result;
        }

        private static OcrOutput RecognizeInternal(Bitmap source) {
            OcrEngineMode mode = _engineMode;

            // 1. 优先尝试本机 PC 微信离线 OCR（Auto 或 WeChat 模式）
            if ((mode == OcrEngineMode.Auto || mode == OcrEngineMode.WeChat) && WeChatEngine.IsAvailable) {
                try {
                    string wxText = WeChatEngine.Recognize(source);
                    return new OcrOutput(wxText, WeChatEngine.DisplayName);
                } catch {
                    // 微信 OCR 异常（如微信版本接口变化）时自动向下回退
                }
            }

            // 2. 次优尝试本地按需 RapidOCR（除显式选择 Windows OCR 外均允许作为首选或回退）
            if (mode != OcrEngineMode.WindowsOcr && RapidEngine.IsAvailable) {
                try {
                    string rapidText = RapidEngine.Recognize(source);
                    return new OcrOutput(rapidText, RapidEngine.DisplayName);
                } catch {
                    // RapidOCR 单次调用内部已在 finally 强制回收进程，异常时继续回退
                }
            }

            // 3. 最终兜底：系统内置 Windows.Media.Ocr
            string winText = WindowsEngine.Recognize(source);
            return new OcrOutput(winText, WindowsEngine.DisplayName);
        }
    }
}
