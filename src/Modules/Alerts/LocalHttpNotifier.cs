using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using PersonalHub.Core;

namespace PersonalHub.Modules.Alerts {
    /// <summary>
    /// 轻量级本机回环 HTTP 通知接收器（仅绑定 127.0.0.1，零第三方依赖，普通权限免 netsh 可用）：
    /// - POST/GET /alert  (或 /error)    -> 强制错误提醒（红点）
    /// - POST/GET /done   (或 /complete) -> 强制完成提示（蓝点）
    /// - POST/GET /notify (或 /)         -> 智能分流（优先 level/type 字段，其次关键词识别错误/完成）
    /// - GET      /ping   (或 /health)   -> 健康检查 {"ok":true,"status":"pong"}
    /// - POST/GET /clear  (?scope=...)   -> 清空全部或指定类型提醒
    /// 安全防护：严格回环监听、拒绝携带 Origin 头的浏览器跨站请求（防 CSRF）、可选 Token 校验。
    /// </summary>
    internal sealed class LocalHttpNotifier : IDisposable {
        private const int MaxHeaderBytes = 16 * 1024;
        private const int MaxBodyBytes = 64 * 1024;
        private const int SocketTimeoutMs = 3000;

        private static readonly string[] ChineseErrorKeywords = new[] {
            "失败", "错误", "异常", "超时", "崩溃", "报错", "中止", "中断",
            "断开", "掉线", "卡死", "过期", "无法", "出错", "未通过", "告警"
        };

        private static readonly string[] EnglishErrorWords = new[] {
            "error", "err", "fail", "failed", "failure", "exception", "timeout",
            "crash", "crashed", "fatal", "panic", "abort", "aborted", "oom",
            "traceback", "denied", "refused", "unreachable"
        };

        private readonly AlertService _alertService;
        private readonly object _lock = new object();

        private TcpListener _listener;
        private Thread _acceptThread;
        private volatile bool _stopping;
        private bool _disposed;
        private bool _enabled;
        private int _port = AppSettings.DefaultHttpNotifyPort;
        private string _token = string.Empty;
        private bool _isListening;
        private string _lastError = string.Empty;

        public LocalHttpNotifier(AlertService alertService) {
            if (alertService == null) throw new ArgumentNullException("alertService");
            _alertService = alertService;
        }

        public bool IsListening {
            get { lock (_lock) { return _isListening; } }
        }

        public int ActivePort {
            get { lock (_lock) { return _port; } }
        }

        public string LastError {
            get { lock (_lock) { return _lastError; } }
        }

        public string GetStatusSummary() {
            lock (_lock) {
                if (!_enabled) return "已关闭";
                if (_isListening) {
                    return string.Format("127.0.0.1:{0}", _port);
                }
                return string.IsNullOrEmpty(_lastError) ? "未启动" : _lastError;
            }
        }

        public bool Configure(bool enabled, int port, string token) {
            int clampedPort = AppSettings.ClampHttpPort(port);
            string normalizedToken = token == null ? string.Empty : token.Trim();

            lock (_lock) {
                if (_disposed) return false;

                if (enabled && _enabled && _isListening && _port == clampedPort) {
                    _token = normalizedToken;
                    return true;
                }
                if (!enabled && !_enabled && !_isListening) {
                    _port = clampedPort;
                    _token = normalizedToken;
                    _lastError = string.Empty;
                    return true;
                }

                StopLocked();

                _enabled = enabled;
                _port = clampedPort;
                _token = normalizedToken;
                _lastError = string.Empty;

                if (!enabled) {
                    return true;
                }

                try {
                    var listener = new TcpListener(IPAddress.Loopback, clampedPort);
                    listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
                    listener.Start(16);

                    _stopping = false;
                    _listener = listener;
                    _isListening = true;
                    _acceptThread = new Thread(() => AcceptLoop(listener));
                    _acceptThread.IsBackground = true;
                    _acceptThread.Name = "PersonalHub.HttpNotifier";
                    _acceptThread.Start();
                    return true;
                } catch (SocketException ex) {
                    _isListening = false;
                    _lastError = string.Format("端口 {0} 占用或不可用 ({1})", clampedPort, ex.SocketErrorCode);
                    return false;
                } catch (Exception ex) {
                    _isListening = false;
                    _lastError = "启动失败: " + ex.Message;
                    return false;
                }
            }
        }

        private void StopLocked() {
            _stopping = true;
            _isListening = false;

            TcpListener listener = _listener;
            _listener = null;
            if (listener != null) {
                try { listener.Stop(); } catch { }
            }

            Thread thread = _acceptThread;
            _acceptThread = null;
            if (thread != null && thread.IsAlive && thread != Thread.CurrentThread) {
                try { thread.Join(500); } catch { }
            }
        }

        private void AcceptLoop(TcpListener listener) {
            while (!_stopping) {
                TcpClient client = null;
                try {
                    client = listener.AcceptTcpClient();
                } catch {
                    if (_stopping) break;
                    Thread.Sleep(50);
                    continue;
                }

                if (_stopping) {
                    try { client.Close(); } catch { }
                    break;
                }

                TcpClient captured = client;
                ThreadPool.QueueUserWorkItem(_ => HandleClientSafe(captured));
            }
        }

        private void HandleClientSafe(TcpClient client) {
            using (client) {
                try {
                    client.ReceiveTimeout = SocketTimeoutMs;
                    client.SendTimeout = SocketTimeoutMs;
                    using (NetworkStream stream = client.GetStream()) {
                        HandleHttpRequest(stream);
                    }
                } catch {
                }
            }
        }

        private void HandleHttpRequest(NetworkStream stream) {
            string requestLine;
            Dictionary<string, string> headers;
            byte[] initialRemainder;
            int headerStatus = ReadHeaderBlock(stream, out requestLine, out headers, out initialRemainder);
            if (headerStatus == 413) {
                WriteJsonResponse(stream, 413, "Payload Too Large", "{\"ok\":false,\"error\":\"Header too large\"}");
                return;
            }
            if (headerStatus != 200 || string.IsNullOrWhiteSpace(requestLine)) {
                WriteJsonResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"Malformed HTTP request\"}");
                return;
            }

            string[] parts = requestLine.Split(' ');
            if (parts.Length < 2) {
                WriteJsonResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"Invalid request line\"}");
                return;
            }

            string method = parts[0].Trim().ToUpperInvariant();
            string rawTarget = parts[1].Trim();

            // 零配置防浏览器跨站 CSRF：拦截任何带 Origin 请求头的浏览器跨站请求与预检请求
            string origin;
            if (method == "OPTIONS" || (headers.TryGetValue("Origin", out origin) && !string.IsNullOrWhiteSpace(origin))) {
                WriteJsonResponse(stream, 403, "Forbidden", "{\"ok\":false,\"error\":\"Cross-origin requests are blocked\"}");
                return;
            }

            // 兼容少量客户端发送绝对 URL（如 POST http://127.0.0.1:18765/notify HTTP/1.1）
            if (rawTarget.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                rawTarget.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) {
                Uri uri;
                if (Uri.TryCreate(rawTarget, UriKind.Absolute, out uri)) {
                    rawTarget = uri.PathAndQuery;
                }
            }

            string path = rawTarget;
            string queryString = string.Empty;
            int qIdx = rawTarget.IndexOf('?');
            if (qIdx >= 0) {
                path = rawTarget.Substring(0, qIdx);
                queryString = rawTarget.Substring(qIdx + 1);
            }
            path = NormalizePath(path);
            Dictionary<string, string> query = ParseFormOrQuery(queryString);

            string bodyText = string.Empty;
            if (method == "POST" || method == "PUT") {
                string expect;
                if (headers.TryGetValue("Expect", out expect) &&
                    expect != null &&
                    expect.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0) {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(cont, 0, cont.Length);
                    stream.Flush();
                }

                byte[] bodyBytes;
                int bodyStatus = ReadBody(stream, headers, initialRemainder, out bodyBytes);
                if (bodyStatus == 413) {
                    WriteJsonResponse(stream, 413, "Payload Too Large", "{\"ok\":false,\"error\":\"Body exceeds 64 KB limit\"}");
                    return;
                }
                if (bodyStatus != 200) {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"Invalid request body\"}");
                    return;
                }
                if (bodyBytes != null && bodyBytes.Length > 0) {
                    bodyText = DecodeUtf8StripBom(bodyBytes);
                }
            }

            // 健康检查接口免鉴权（允许外部工具直接测试连通性）
            if (path == "/ping" || path == "/health") {
                if (method != "GET" && method != "HEAD" && method != "POST") {
                    WriteJsonResponse(stream, 405, "Method Not Allowed", "{\"ok\":false,\"error\":\"Method not allowed\"}");
                    return;
                }
                if (method == "HEAD") {
                    WriteHeadResponse(stream, 200, "OK");
                } else {
                    WriteJsonResponse(stream, 200, "OK", "{\"ok\":true,\"status\":\"pong\"}");
                }
                return;
            }

            // 解析 Body 载荷（JSON / Form / Plain）
            string contentType;
            headers.TryGetValue("Content-Type", out contentType);
            Dictionary<string, object> jsonBody = null;
            Dictionary<string, string> formBody = null;
            ParsePayload(bodyText, contentType, out jsonBody, out formBody);

            // 可选 Token 鉴权（未配置 Token 时直接放行）
            string expectedToken;
            lock (_lock) { expectedToken = _token; }
            if (!string.IsNullOrEmpty(expectedToken)) {
                string provided = ExtractToken(headers, query, jsonBody, formBody);
                if (!FixedTimeEquals(expectedToken, provided)) {
                    WriteJsonResponse(stream, 401, "Unauthorized", "{\"ok\":false,\"error\":\"Invalid or missing token\"}");
                    return;
                }
            }

            if (path == "/clear") {
                if (method != "POST" && method != "GET") {
                    WriteJsonResponse(stream, 405, "Method Not Allowed", "{\"ok\":false,\"error\":\"Method not allowed\"}");
                    return;
                }
                string scope = FirstNonEmpty(
                    GetString(query, "scope"),
                    GetString(query, "type"),
                    GetJsonString(jsonBody, "scope"),
                    GetJsonString(jsonBody, "type"),
                    GetString(formBody, "scope"),
                    GetString(formBody, "type")
                );
                AlertKind? filter;
                if (!AlertService.TryParseClearScope(scope, out filter)) {
                    WriteJsonResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"Invalid clear scope\"}");
                    return;
                }
                _alertService.ClearAlerts(filter);
                WriteJsonResponse(stream, 200, "OK", "{\"ok\":true}");
                return;
            }

            bool isAlertRoute = (path == "/alert" || path == "/error");
            bool isDoneRoute = (path == "/done" || path == "/complete");
            bool isNotifyRoute = (path == "/notify" || path == "/");
            if (!isAlertRoute && !isDoneRoute && !isNotifyRoute) {
                WriteJsonResponse(stream, 404, "Not Found", "{\"ok\":false,\"error\":\"Unknown endpoint\"}");
                return;
            }
            if (method != "POST" && method != "GET" && method != "PUT") {
                WriteJsonResponse(stream, 405, "Method Not Allowed", "{\"ok\":false,\"error\":\"Method not allowed\"}");
                return;
            }

            string source;
            string title;
            string message;
            ExtractNoticeFields(query, jsonBody, formBody, bodyText, out source, out title, out message);
            if (string.IsNullOrWhiteSpace(message)) {
                WriteJsonResponse(stream, 400, "Bad Request", "{\"ok\":false,\"error\":\"Empty message\"}");
                return;
            }

            AlertKind kind;
            if (isAlertRoute) {
                kind = AlertKind.Error;
            } else if (isDoneRoute) {
                kind = AlertKind.Done;
            } else {
                string explicitLevel = FirstNonEmpty(
                    GetString(query, "level"),
                    GetString(query, "type"),
                    GetString(query, "kind"),
                    GetJsonString(jsonBody, "level"),
                    GetJsonString(jsonBody, "type"),
                    GetJsonString(jsonBody, "kind"),
                    GetString(formBody, "level"),
                    GetString(formBody, "type"),
                    GetString(formBody, "kind")
                );
                kind = ClassifyNoticeKind(explicitLevel, title, message);
            }

            _alertService.AddNotice(kind, source, message);
            string kindStr = kind == AlertKind.Error ? "error" : "done";
            string resp = string.Format(
                "{{\"ok\":true,\"kind\":\"{0}\",\"source\":\"{1}\"}}",
                kindStr,
                JsonCodec.EscapeString(source)
            );
            WriteJsonResponse(stream, 200, "OK", resp);
        }

        internal static AlertKind ClassifyNoticeKind(string explicitLevel, string title, string message) {
            if (!string.IsNullOrWhiteSpace(explicitLevel)) {
                string lv = explicitLevel.Trim().ToLowerInvariant();
                if (lv == "error" || lv == "alert" || lv == "err" || lv == "fail" ||
                    lv == "failed" || lv == "critical" || lv == "fatal" || lv == "warn" || lv == "warning") {
                    return AlertKind.Error;
                }
                if (lv == "done" || lv == "complete" || lv == "completed" ||
                    lv == "ok" || lv == "success" || lv == "succeeded" || lv == "info") {
                    return AlertKind.Done;
                }
            }

            string combined = ((title ?? string.Empty) + " " + (message ?? string.Empty)).Trim();
            if (combined.Length == 0) return AlertKind.Done;

            for (int i = 0; i < ChineseErrorKeywords.Length; i++) {
                if (combined.IndexOf(ChineseErrorKeywords[i], StringComparison.Ordinal) >= 0) {
                    return AlertKind.Error;
                }
            }
            if (combined.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0) {
                return AlertKind.Error;
            }
            for (int i = 0; i < EnglishErrorWords.Length; i++) {
                if (ContainsAsciiWordIgnoreCase(combined, EnglishErrorWords[i])) {
                    return AlertKind.Error;
                }
            }
            return AlertKind.Done;
        }

        private static bool ContainsAsciiWordIgnoreCase(string text, string word) {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word)) return false;
            int idx = 0;
            while (idx <= text.Length - word.Length) {
                int found = text.IndexOf(word, idx, StringComparison.OrdinalIgnoreCase);
                if (found < 0) return false;
                bool leftOk = (found == 0) || !IsAsciiWordChar(text[found - 1]);
                int end = found + word.Length;
                bool rightOk = (end >= text.Length) || !IsAsciiWordChar(text[end]);
                if (leftOk && rightOk) return true;
                idx = found + 1;
            }
            return false;
        }

        private static bool IsAsciiWordChar(char c) {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_';
        }

        private static void ParsePayload(
            string bodyText,
            string contentType,
            out Dictionary<string, object> jsonBody,
            out Dictionary<string, string> formBody
        ) {
            jsonBody = null;
            formBody = null;
            if (string.IsNullOrWhiteSpace(bodyText)) return;

            string trimmed = bodyText.TrimStart();
            bool looksJson = (!string.IsNullOrEmpty(contentType) &&
                              contentType.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0)
                             || trimmed.StartsWith("{", StringComparison.Ordinal);

            if (looksJson) {
                try {
                    object parsed = JsonCodec.Parse(trimmed);
                    jsonBody = parsed as Dictionary<string, object>;
                } catch {
                    jsonBody = null;
                }
                if (jsonBody != null) return;
            }

            if (!string.IsNullOrEmpty(contentType) &&
                contentType.IndexOf("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) >= 0) {
                formBody = ParseFormOrQuery(bodyText);
            }
        }

        private static void ExtractNoticeFields(
            Dictionary<string, string> query,
            Dictionary<string, object> jsonBody,
            Dictionary<string, string> formBody,
            string rawBody,
            out string source,
            out string title,
            out string message
        ) {
            string querySource = FirstNonEmpty(GetString(query, "source"), GetString(query, "src"));
            string bodySource = FirstNonEmpty(
                GetJsonString(jsonBody, "source"),
                GetJsonString(jsonBody, "src"),
                GetJsonString(jsonBody, "app"),
                GetJsonString(jsonBody, "name"),
                GetString(formBody, "source"),
                GetString(formBody, "src"),
                GetString(formBody, "app"),
                GetString(formBody, "name")
            );

            title = FirstNonEmpty(
                GetJsonString(jsonBody, "title"),
                GetJsonString(jsonBody, "subject"),
                GetString(formBody, "title"),
                GetString(formBody, "subject"),
                GetString(query, "title"),
                GetString(query, "subject")
            );

            string content = FirstNonEmpty(
                GetJsonContentString(jsonBody),
                GetString(formBody, "message"),
                GetString(formBody, "content"),
                GetString(formBody, "text"),
                GetString(formBody, "body"),
                GetString(formBody, "msg"),
                GetString(formBody, "desp"),
                GetString(query, "message"),
                GetString(query, "content"),
                GetString(query, "text"),
                GetString(query, "msg")
            );

            // 若既不是 JSON 也不是 Form，则直接将纯文本正文作为消息内容
            if (string.IsNullOrWhiteSpace(content) && jsonBody == null && formBody == null && !string.IsNullOrWhiteSpace(rawBody)) {
                content = rawBody.Trim();
            }

            if (!string.IsNullOrWhiteSpace(querySource)) {
                source = querySource.Trim();
                message = CombineTitleAndContent(title, content);
            } else if (!string.IsNullOrWhiteSpace(bodySource)) {
                source = bodySource.Trim();
                message = CombineTitleAndContent(title, content);
            } else if (!string.IsNullOrWhiteSpace(title)) {
                source = title.Trim();
                message = !string.IsNullOrWhiteSpace(content) ? content.Trim() : title.Trim();
            } else {
                source = "Webhook";
                message = content == null ? string.Empty : content.Trim();
            }
        }

        private static string CombineTitleAndContent(string title, string content) {
            bool hasTitle = !string.IsNullOrWhiteSpace(title);
            bool hasContent = !string.IsNullOrWhiteSpace(content);
            if (hasTitle && hasContent) {
                return title.Trim() + " - " + content.Trim();
            }
            if (hasContent) return content.Trim();
            if (hasTitle) return title.Trim();
            return string.Empty;
        }

        private static string GetJsonContentString(Dictionary<string, object> jsonBody) {
            if (jsonBody == null) return null;
            string direct = FirstNonEmpty(
                GetJsonString(jsonBody, "message"),
                GetJsonString(jsonBody, "content"),
                GetJsonString(jsonBody, "text"),
                GetJsonString(jsonBody, "body"),
                GetJsonString(jsonBody, "msg"),
                GetJsonString(jsonBody, "desp")
            );
            if (!string.IsNullOrWhiteSpace(direct)) return direct;

            // 兼容部分聊天机器人 Webhook 的嵌套结构（如 {"content":{"text":"..."}}）
            foreach (KeyValuePair<string, object> kv in jsonBody) {
                if (string.Equals(kv.Key, "content", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "text", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "markdown", StringComparison.OrdinalIgnoreCase)) {
                    var nested = kv.Value as Dictionary<string, object>;
                    if (nested != null) {
                        string inner = FirstNonEmpty(
                            GetJsonString(nested, "text"),
                            GetJsonString(nested, "content"),
                            GetJsonString(nested, "message")
                        );
                        if (!string.IsNullOrWhiteSpace(inner)) return inner;
                    }
                }
            }
            return null;
        }

        private static string GetJsonString(Dictionary<string, object> dict, string key) {
            if (dict == null) return null;
            foreach (KeyValuePair<string, object> kv in dict) {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) {
                    if (kv.Value == null) return null;
                    if (kv.Value is Dictionary<string, object> || kv.Value is List<object>) return null;
                    return JsonCodec.GetStringIgnoreCase(dict, kv.Key);
                }
            }
            return null;
        }

        private static string ExtractToken(
            Dictionary<string, string> headers,
            Dictionary<string, string> query,
            Dictionary<string, object> jsonBody,
            Dictionary<string, string> formBody
        ) {
            string tok = GetString(headers, "X-Token");
            if (!string.IsNullOrWhiteSpace(tok)) return tok.Trim();

            string auth = GetString(headers, "Authorization");
            if (!string.IsNullOrWhiteSpace(auth)) {
                string a = auth.Trim();
                if (a.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) {
                    return a.Substring(7).Trim();
                }
                return a;
            }

            tok = FirstNonEmpty(
                GetString(query, "token"),
                GetJsonString(jsonBody, "token"),
                GetString(formBody, "token")
            );
            return tok == null ? string.Empty : tok.Trim();
        }

        private static bool FixedTimeEquals(string expected, string actual) {
            if (expected == null || actual == null) return false;
            if (expected.Length != actual.Length) return false;
            int diff = 0;
            for (int i = 0; i < expected.Length; i++) {
                diff |= expected[i] ^ actual[i];
            }
            return diff == 0;
        }

        private static string NormalizePath(string path) {
            if (string.IsNullOrWhiteSpace(path)) return "/";
            string p = path.Trim().ToLowerInvariant();
            while (p.Length > 1 && p.EndsWith("/", StringComparison.Ordinal)) {
                p = p.Substring(0, p.Length - 1);
            }
            return p;
        }

        private static int ReadHeaderBlock(
            NetworkStream stream,
            out string requestLine,
            out Dictionary<string, string> headers,
            out byte[] remainder
        ) {
            requestLine = null;
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            remainder = new byte[0];

            var ms = new MemoryStream();
            byte[] buf = new byte[2048];
            int headerEnd = -1;
            int sepLen = 0;

            while (ms.Length <= MaxHeaderBytes) {
                int read = stream.Read(buf, 0, buf.Length);
                if (read <= 0) break;
                ms.Write(buf, 0, read);

                byte[] arr = ms.GetBuffer();
                int len = (int)ms.Length;
                headerEnd = FindHeaderTerminator(arr, len, out sepLen);
                if (headerEnd >= 0) break;
            }

            if (headerEnd < 0) {
                return ms.Length > MaxHeaderBytes ? 413 : 400;
            }

            byte[] all = ms.ToArray();
            string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
            int bodyStart = headerEnd + sepLen;
            int remLen = all.Length - bodyStart;
            if (remLen > 0) {
                remainder = new byte[remLen];
                Buffer.BlockCopy(all, bodyStart, remainder, 0, remLen);
            }

            string[] lines = headerText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0])) {
                return 400;
            }
            requestLine = lines[0].Trim();
            for (int i = 1; i < lines.Length; i++) {
                string line = lines[i];
                if (string.IsNullOrWhiteSpace(line)) continue;
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string k = line.Substring(0, colon).Trim();
                string v = line.Substring(colon + 1).Trim();
                headers[k] = v;
            }
            return 200;
        }

        private static int FindHeaderTerminator(byte[] data, int len, out int sepLen) {
            for (int i = 0; i < len; i++) {
                if (i + 3 < len && data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n') {
                    sepLen = 4;
                    return i;
                }
                if (i + 1 < len && data[i] == '\n' && data[i + 1] == '\n') {
                    sepLen = 2;
                    return i;
                }
            }
            sepLen = 0;
            return -1;
        }

        private static int ReadBody(
            NetworkStream stream,
            Dictionary<string, string> headers,
            byte[] initialRemainder,
            out byte[] body
        ) {
            body = new byte[0];

            string te;
            if (headers.TryGetValue("Transfer-Encoding", out te) &&
                te != null &&
                te.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0) {
                return ReadChunkedBody(stream, initialRemainder, out body);
            }

            string clRaw;
            if (!headers.TryGetValue("Content-Length", out clRaw) || string.IsNullOrWhiteSpace(clRaw)) {
                body = initialRemainder ?? new byte[0];
                return body.Length > MaxBodyBytes ? 413 : 200;
            }

            int contentLength;
            if (!int.TryParse(clRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLength) || contentLength < 0) {
                return 400;
            }
            if (contentLength > MaxBodyBytes) {
                return 413;
            }
            if (contentLength == 0) {
                return 200;
            }

            byte[] result = new byte[contentLength];
            int copied = 0;
            if (initialRemainder != null && initialRemainder.Length > 0) {
                int take = Math.Min(initialRemainder.Length, contentLength);
                Buffer.BlockCopy(initialRemainder, 0, result, 0, take);
                copied = take;
            }
            while (copied < contentLength) {
                int read = stream.Read(result, copied, contentLength - copied);
                if (read <= 0) break;
                copied += read;
            }
            if (copied < contentLength) {
                return 400;
            }
            body = result;
            return 200;
        }

        private static int ReadChunkedBody(NetworkStream stream, byte[] initialRemainder, out byte[] body) {
            body = new byte[0];
            var raw = new List<byte>();
            if (initialRemainder != null && initialRemainder.Length > 0) {
                raw.AddRange(initialRemainder);
            }
            var decoded = new MemoryStream();
            byte[] buf = new byte[2048];
            int pos = 0;

            while (true) {
                // 读取 chunk size 行
                int lineEnd = -1;
                while (true) {
                    lineEnd = FindCrlf(raw, pos);
                    if (lineEnd >= 0) break;
                    if (raw.Count > MaxBodyBytes + 4096) return 413;
                    int r = stream.Read(buf, 0, buf.Length);
                    if (r <= 0) return 400;
                    for (int i = 0; i < r; i++) raw.Add(buf[i]);
                }

                string sizeLine = Encoding.ASCII.GetString(raw.GetRange(pos, lineEnd - pos).ToArray()).Trim();
                int semi = sizeLine.IndexOf(';');
                if (semi >= 0) sizeLine = sizeLine.Substring(0, semi).Trim();
                int chunkSize;
                if (!int.TryParse(sizeLine, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out chunkSize) || chunkSize < 0) {
                    return 400;
                }
                pos = lineEnd + 2;
                if (chunkSize == 0) {
                    body = decoded.ToArray();
                    return 200;
                }
                if (decoded.Length + chunkSize > MaxBodyBytes) {
                    return 413;
                }

                while (raw.Count - pos < chunkSize + 2) {
                    int r = stream.Read(buf, 0, buf.Length);
                    if (r <= 0) return 400;
                    for (int i = 0; i < r; i++) raw.Add(buf[i]);
                }

                decoded.Write(raw.GetRange(pos, chunkSize).ToArray(), 0, chunkSize);
                pos += chunkSize + 2;
            }
        }

        private static int FindCrlf(List<byte> data, int start) {
            for (int i = start; i + 1 < data.Count; i++) {
                if (data[i] == '\r' && data[i + 1] == '\n') return i;
            }
            return -1;
        }

        private static Dictionary<string, string> ParseFormOrQuery(string text) {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(text)) return dict;
            string[] pairs = text.Split('&');
            for (int i = 0; i < pairs.Length; i++) {
                string pair = pairs[i];
                if (string.IsNullOrEmpty(pair)) continue;
                int eq = pair.IndexOf('=');
                if (eq < 0) {
                    string k = UrlDecodeUtf8(pair);
                    if (!string.IsNullOrEmpty(k)) dict[k] = string.Empty;
                } else {
                    string k = UrlDecodeUtf8(pair.Substring(0, eq));
                    string v = UrlDecodeUtf8(pair.Substring(eq + 1));
                    if (!string.IsNullOrEmpty(k)) dict[k] = v;
                }
            }
            return dict;
        }

        private static string UrlDecodeUtf8(string s) {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var bytes = new List<byte>(s.Length);
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (c == '+') {
                    bytes.Add((byte)' ');
                } else if (c == '%' && i + 2 < s.Length) {
                    int hi = HexVal(s[i + 1]);
                    int lo = HexVal(s[i + 2]);
                    if (hi >= 0 && lo >= 0) {
                        bytes.Add((byte)((hi << 4) | lo));
                        i += 2;
                    } else {
                        byte[] encoded = Encoding.UTF8.GetBytes(new[] { c });
                        bytes.AddRange(encoded);
                    }
                } else {
                    byte[] encoded = Encoding.UTF8.GetBytes(new[] { c });
                    bytes.AddRange(encoded);
                }
            }
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        private static int HexVal(char c) {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        private static string DecodeUtf8StripBom(byte[] bytes) {
            if (bytes == null || bytes.Length == 0) return string.Empty;
            int offset = 0;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) {
                offset = 3;
            }
            return Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        }

        private static string GetString(Dictionary<string, string> dict, string key) {
            if (dict == null || string.IsNullOrEmpty(key)) return null;
            string val;
            return dict.TryGetValue(key, out val) ? val : null;
        }

        private static string FirstNonEmpty(params string[] values) {
            if (values == null) return null;
            for (int i = 0; i < values.Length; i++) {
                if (!string.IsNullOrWhiteSpace(values[i])) {
                    return values[i];
                }
            }
            return null;
        }

        private static void WriteHeadResponse(NetworkStream stream, int statusCode, string reason) {
            string header = string.Format(
                "HTTP/1.1 {0} {1}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                statusCode,
                reason
            );
            byte[] data = Encoding.ASCII.GetBytes(header);
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        private static void WriteJsonResponse(NetworkStream stream, int statusCode, string reason, string jsonBody) {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody ?? "{}");
            string header = string.Format(
                "HTTP/1.1 {0} {1}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {2}\r\nConnection: close\r\n\r\n",
                statusCode,
                reason,
                bodyBytes.Length
            );
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            stream.Write(bodyBytes, 0, bodyBytes.Length);
            stream.Flush();
        }

        public void Dispose() {
            lock (_lock) {
                if (_disposed) return;
                _disposed = true;
                StopLocked();
            }
        }
    }
}
