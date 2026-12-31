using System;
using System.IO;
using System.Text;

namespace PersonalHub.Core {
    internal enum PinZoomAnchor {
        Cursor,
        TopLeft
    }

    internal enum OcrEngineMode {
        Auto = 0,
        WeChat = 1,
        RapidOcr = 2,
        WindowsOcr = 3
    }

    internal sealed class AppSettings {
        public const int MinDelaySeconds = 1;
        public const int MaxDelaySeconds = 300;
        public const int DefaultHttpNotifyPort = 18765;
        public const int MinHttpNotifyPort = 1024;
        public const int MaxHttpNotifyPort = 65535;

        private readonly string _path;

        public string QuickEntryDir { get; set; }
        public string RecordingSaveDir { get; set; }
        public bool CaptureCursor { get; set; }
        public PinZoomAnchor PinZoomAnchor { get; set; }
        public OcrEngineMode OcrEngineMode { get; set; }
        public int DelaySeconds { get; set; }
        public bool HttpNotifyEnabled { get; set; }
        public int HttpNotifyPort { get; set; }
        public string HttpNotifyToken { get; set; }

        public string FilePath {
            get { return _path; }
        }

        public AppSettings(string path) {
            _path = path;
            QuickEntryDir = string.Empty;
            RecordingSaveDir = ResolveDefaultRecordingDir();
            CaptureCursor = false;
            PinZoomAnchor = PinZoomAnchor.Cursor;
            OcrEngineMode = OcrEngineMode.Auto;
            DelaySeconds = 3;
            HttpNotifyEnabled = false;
            HttpNotifyPort = DefaultHttpNotifyPort;
            HttpNotifyToken = string.Empty;
            Load();
        }

        public void Load() {
            if (string.IsNullOrEmpty(_path) || !File.Exists(_path)) return;
            try {
                string[] lines = File.ReadAllLines(_path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++) {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();

                    if (string.Equals(k, "general.quickEntryDir", StringComparison.OrdinalIgnoreCase)) {
                        QuickEntryDir = v;
                    } else if (string.Equals(k, "recording.saveDir", StringComparison.OrdinalIgnoreCase)) {
                        if (!string.IsNullOrWhiteSpace(v)) RecordingSaveDir = v;
                    } else if (string.Equals(k, "screenshot.captureCursor", StringComparison.OrdinalIgnoreCase)) {
                        bool parsed;
                        if (bool.TryParse(v, out parsed)) CaptureCursor = parsed;
                    } else if (string.Equals(k, "pin.zoomAnchor", StringComparison.OrdinalIgnoreCase)) {
                        PinZoomAnchor = string.Equals(v, "topLeft", StringComparison.OrdinalIgnoreCase)
                            ? PinZoomAnchor.TopLeft
                            : PinZoomAnchor.Cursor;
                    } else if (string.Equals(k, "ocr.engine", StringComparison.OrdinalIgnoreCase)) {
                        OcrEngineMode = ParseOcrEngineMode(v);
                    } else if (string.Equals(k, "screenshot.delaySeconds", StringComparison.OrdinalIgnoreCase)) {
                        int sec;
                        if (int.TryParse(v, out sec)) {
                            DelaySeconds = ClampDelaySeconds(sec);
                        }
                    } else if (string.Equals(k, "alerts.httpEnabled", StringComparison.OrdinalIgnoreCase)) {
                        bool parsed;
                        if (bool.TryParse(v, out parsed)) HttpNotifyEnabled = parsed;
                    } else if (string.Equals(k, "alerts.httpPort", StringComparison.OrdinalIgnoreCase)) {
                        int port;
                        if (int.TryParse(v, out port)) {
                            HttpNotifyPort = ClampHttpPort(port);
                        }
                    } else if (string.Equals(k, "alerts.httpToken", StringComparison.OrdinalIgnoreCase)) {
                        HttpNotifyToken = v;
                    }
                }
            } catch {
            }
        }

        public void Save() {
            if (string.IsNullOrEmpty(_path)) return;
            try {
                string dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) {
                    Directory.CreateDirectory(dir);
                }
                var sb = new StringBuilder();
                sb.AppendLine("# PersonalHub settings");
                sb.Append("general.quickEntryDir=").AppendLine(QuickEntryDir ?? string.Empty);
                sb.Append("recording.saveDir=").AppendLine(RecordingSaveDir ?? string.Empty);
                sb.Append("screenshot.captureCursor=").AppendLine(CaptureCursor ? "true" : "false");
                sb.Append("screenshot.delaySeconds=").AppendLine(ClampDelaySeconds(DelaySeconds).ToString());
                sb.Append("pin.zoomAnchor=").AppendLine(PinZoomAnchor == PinZoomAnchor.TopLeft ? "topLeft" : "cursor");
                sb.Append("ocr.engine=").AppendLine(FormatOcrEngineMode(OcrEngineMode));
                sb.Append("alerts.httpEnabled=").AppendLine(HttpNotifyEnabled ? "true" : "false");
                sb.Append("alerts.httpPort=").AppendLine(ClampHttpPort(HttpNotifyPort).ToString());
                if (!string.IsNullOrEmpty(HttpNotifyToken)) {
                    sb.Append("alerts.httpToken=").AppendLine(HttpNotifyToken);
                }
                File.WriteAllText(_path, sb.ToString(), Encoding.UTF8);
            } catch {
            }
        }

        public static int ClampDelaySeconds(int seconds) {
            if (seconds < MinDelaySeconds) return MinDelaySeconds;
            if (seconds > MaxDelaySeconds) return MaxDelaySeconds;
            return seconds;
        }

        public static int ClampHttpPort(int port) {
            if (port < MinHttpNotifyPort) return MinHttpNotifyPort;
            if (port > MaxHttpNotifyPort) return MaxHttpNotifyPort;
            return port;
        }

        public static OcrEngineMode ParseOcrEngineMode(string raw) {
            if (string.Equals(raw, "wechat", StringComparison.OrdinalIgnoreCase)) return OcrEngineMode.WeChat;
            if (string.Equals(raw, "rapid", StringComparison.OrdinalIgnoreCase)) return OcrEngineMode.RapidOcr;
            if (string.Equals(raw, "windows", StringComparison.OrdinalIgnoreCase)) return OcrEngineMode.WindowsOcr;
            return OcrEngineMode.Auto;
        }

        public static string FormatOcrEngineMode(OcrEngineMode mode) {
            if (mode == OcrEngineMode.WeChat) return "wechat";
            if (mode == OcrEngineMode.RapidOcr) return "rapid";
            if (mode == OcrEngineMode.WindowsOcr) return "windows";
            return "auto";
        }

        private static string ResolveDefaultRecordingDir() {
            try {
                string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                if (!string.IsNullOrEmpty(videos) && Directory.Exists(videos)) return videos;
            } catch {
            }
            try {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop)) return desktop;
            } catch {
            }
            return string.Empty;
        }
    }
}
