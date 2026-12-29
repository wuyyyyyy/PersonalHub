using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using PersonalHub.Core.Platform;

namespace PersonalHub.Modules.Ocr {
    /// <summary>
    /// 本地可选 RapidOCR-json（PP-OCRv4）单次按需引擎：
    /// 采用原生单次 --image_path 模式（不进入 RapidOCR-json 的 stdin 常驻循环，彻底规避 EOF 单核空转与 code 299），
    /// 配合 Windows Job Object 与 finally 临时文件清理，实现零常驻、用完即退。
    /// </summary>
    internal sealed class RapidOcrEngine : IOcrEngine {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetShortPathName(string lpszLongPath, StringBuilder lpszShortPath, uint cchBuffer);

        public string CustomOcrDir { get; set; }

        public string DisplayName {
            get { return "RapidOCR"; }
        }

        public bool IsAvailable {
            get {
                string exe, modelsDir, det, cls, rec, keys;
                return TryResolveFiles(out exe, out modelsDir, out det, out cls, out rec, out keys);
            }
        }

        public string Recognize(Bitmap source) {
            string exePath, modelsDir, detFile, clsFile, recFile, keysFile;
            if (!TryResolveFiles(out exePath, out modelsDir, out detFile, out clsFile, out recFile, out keysFile)) {
                throw new FileNotFoundException("找不到 RapidOCR 离线引擎文件。");
            }

            string tempPng = Path.Combine(
                Path.GetTempPath(),
                "ph_rapidocr_" + Guid.NewGuid().ToString("N") + ".png"
            );

            Process proc = null;
            ChildProcessJob job = null;
            try {
                OcrTextFormatter.SavePngForOcr(source, tempPng, 40);
                string cliImagePath = ToCliSafePath(tempPng);

                // 使用相对于 WorkingDirectory (ocr\) 的 models 路径，兼容含中文或空格的安装目录
                var argSb = new StringBuilder();
                argSb.Append("--models=\"models\" ");
                argSb.Append("--det=\"").Append(detFile).Append("\" ");
                if (!string.IsNullOrEmpty(clsFile)) {
                    argSb.Append("--cls=\"").Append(clsFile).Append("\" --doAngle=0 ");
                } else {
                    argSb.Append("--doAngle=0 ");
                }
                argSb.Append("--rec=\"").Append(recFile).Append("\" ");
                argSb.Append("--keys=\"").Append(keysFile).Append("\" ");
                argSb.Append("--ensureAscii=1 --maxSideLen=2048 --padding=50 --numThread=4 ");
                argSb.Append("--image_path=\"").Append(cliImagePath).Append("\"");

                var psi = new ProcessStartInfo {
                    FileName = exePath,
                    Arguments = argSb.ToString(),
                    WorkingDirectory = Path.GetDirectoryName(exePath),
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
                    throw new InvalidOperationException("无法启动 RapidOCR 进程。");
                }
                if (job != null) {
                    job.TryAssign(proc);
                }
                OcrService.TrackProcess(proc);
                proc.BeginErrorReadLine();

                string jsonLine = OcrService.ReadJsonResponseLine(proc.StandardOutput, 25000);
                try { proc.WaitForExit(1500); } catch { }

                if (string.IsNullOrEmpty(jsonLine)) {
                    throw new IOException("RapidOCR 未返回结果。");
                }

                return ParseRapidOcrJson(jsonLine);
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

        private static string ToCliSafePath(string fullPath) {
            if (string.IsNullOrEmpty(fullPath)) return fullPath;
            bool hasNonAscii = false;
            for (int i = 0; i < fullPath.Length; i++) {
                if (fullPath[i] > 127) {
                    hasNonAscii = true;
                    break;
                }
            }
            if (!hasNonAscii) return fullPath;

            try {
                var sb = new StringBuilder(512);
                uint len = GetShortPathName(fullPath, sb, (uint)sb.Capacity);
                if (len > 0 && len < sb.Capacity) {
                    return sb.ToString();
                }
            } catch {
            }
            return fullPath;
        }

        private bool TryResolveFiles(
            out string exePath,
            out string modelsDir,
            out string detFile,
            out string clsFile,
            out string recFile,
            out string keysFile
        ) {
            exePath = null;
            modelsDir = null;
            detFile = null;
            clsFile = null;
            recFile = null;
            keysFile = null;

            string ocrDir = !string.IsNullOrEmpty(CustomOcrDir)
                ? CustomOcrDir
                : Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ocr");
            if (string.IsNullOrEmpty(ocrDir) || !Directory.Exists(ocrDir)) return false;

            string candidateExe = Path.Combine(ocrDir, "RapidOCR-json.exe");
            if (!File.Exists(candidateExe)) return false;

            string mDir = Path.Combine(ocrDir, "models");
            if (!Directory.Exists(mDir)) return false;

            string[] onnxFiles = Directory.GetFiles(mDir, "*.onnx");
            string[] txtFiles = Directory.GetFiles(mDir, "*.txt");

            detFile = PickBestFile(onnxFiles, new[] { "ch_pp-ocrv4_det", "v4_det", "det" });
            clsFile = PickBestFile(onnxFiles, new[] { "cls" });
            recFile = PickBestFile(onnxFiles, new[] { "rec_ch_pp-ocrv4", "v4_rec", "ch_pp-ocrv4_rec", "rec" });
            keysFile = PickBestFile(txtFiles, new[] { "dict_chinese", "ppocr_keys", "keys", "dict" });

            if (string.IsNullOrEmpty(detFile) || string.IsNullOrEmpty(recFile) || string.IsNullOrEmpty(keysFile)) {
                return false;
            }

            exePath = candidateExe;
            modelsDir = mDir;
            return true;
        }

        private static string PickBestFile(string[] files, string[] priorityPatterns) {
            for (int p = 0; p < priorityPatterns.Length; p++) {
                string pat = priorityPatterns[p];
                for (int i = 0; i < files.Length; i++) {
                    string name = Path.GetFileName(files[i]);
                    if (name.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0) {
                        return name;
                    }
                }
            }
            return null;
        }

        private static string ParseRapidOcrJson(string json) {
            object rootObj = OcrJsonCodec.Parse(json);
            var root = rootObj as Dictionary<string, object>;
            if (root == null) {
                throw new FormatException("RapidOCR 返回了非 JSON 对象。");
            }

            object codeObj;
            int code = 0;
            if (root.TryGetValue("code", out codeObj) && codeObj is double) {
                code = (int)Math.Round((double)codeObj);
            }

            if (code == 101) {
                return string.Empty;
            }
            if (code != 100) {
                object errObj;
                string err = (root.TryGetValue("data", out errObj) && errObj != null) ? errObj.ToString() : ("code=" + code);
                throw new InvalidOperationException("RapidOCR 错误：" + err);
            }

            object dataObj;
            if (!root.TryGetValue("data", out dataObj)) return string.Empty;
            var arr = dataObj as List<object>;
            if (arr == null || arr.Count == 0) return string.Empty;

            var items = new List<OcrTextBox>();
            for (int i = 0; i < arr.Count; i++) {
                var entry = arr[i] as Dictionary<string, object>;
                if (entry == null) continue;

                object textObj;
                if (!entry.TryGetValue("text", out textObj) || textObj == null) continue;
                string text = textObj.ToString();
                if (string.IsNullOrEmpty(text)) continue;

                double minX = 0, maxX = 0, minY = 0, maxY = 16;
                object boxObj;
                if (entry.TryGetValue("box", out boxObj)) {
                    var pts = boxObj as List<object>;
                    if (pts != null && pts.Count > 0) {
                        minX = double.MaxValue;
                        maxX = double.MinValue;
                        minY = double.MaxValue;
                        maxY = double.MinValue;
                        for (int p = 0; p < pts.Count; p++) {
                            var pt = pts[p] as List<object>;
                            if (pt != null && pt.Count >= 2 && pt[0] is double && pt[1] is double) {
                                double px = (double)pt[0];
                                double py = (double)pt[1];
                                if (px < minX) minX = px;
                                if (px > maxX) maxX = px;
                                if (py < minY) minY = py;
                                if (py > maxY) maxY = py;
                            }
                        }
                        if (minX == double.MaxValue) {
                            minX = 0;
                            maxX = 0;
                            minY = i * 20;
                            maxY = minY + 16;
                        }
                    }
                }

                items.Add(new OcrTextBox {
                    X = minX,
                    Y = minY,
                    Right = Math.Max(minX, maxX),
                    Height = Math.Max(8.0, maxY - minY),
                    Text = text
                });
            }

            return OcrTextFormatter.FormatByVisualRows(items);
        }
    }
}
