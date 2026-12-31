using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace PersonalHub.Modules.Alerts {
    internal enum AlertKind {
        Error,
        Done
    }

    internal sealed class AlertEntry {
        public DateTime Timestamp { get; private set; }
        public AlertKind Kind { get; private set; }
        public string Source { get; private set; }
        public string Message { get; private set; }

        public AlertEntry(DateTime timestamp, string source, string message)
            : this(timestamp, AlertKind.Error, source, message) {
        }

        public AlertEntry(DateTime timestamp, AlertKind kind, string source, string message) {
            Timestamp = timestamp;
            Kind = kind;
            Source = string.IsNullOrWhiteSpace(source) ? "未指定" : source.Trim();
            Message = message ?? string.Empty;
        }
    }

    internal static class IpcProtocol {
        public const byte Version = 1;
        public const string CmdAlert = "ALERT";
        public const string CmdDone = "DONE";
        public const string CmdClear = "CLEAR";
        public const string CmdPing = "PING";

        public const byte StatusOk = 0;
        public const byte StatusUnknown = 1;
        public const byte StatusError = 2;

        public static string GetPipeName() {
            int sessionId = Process.GetCurrentProcess().SessionId;
            string userSid = WindowsIdentity.GetCurrent().User.Value;
            return string.Format("PersonalHub_IPC_S{0}_{1}", sessionId, userSid);
        }

        public static PipeSecurity BuildPipeSecurity() {
            var security = new PipeSecurity();
            SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User;
            SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

            // 允许同一用户的普通权限脚本连接已提权的管理员托盘，但不向其他账户开放
            security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(admins, PipeAccessRights.FullControl, AccessControlType.Allow));
            return security;
        }
    }

    internal sealed class AlertService : IDisposable {
        private const int MaxAlerts = 200;

        private readonly object _lock = new object();
        private readonly List<AlertEntry> _alerts = new List<AlertEntry>();
        private readonly ISynchronizeInvoke _uiInvoker;
        private readonly string _pipeName;
        private readonly PipeSecurity _pipeSecurity;
        private Thread _serverThread;
        private volatile bool _stopping;
        private bool _disposed;

        public event Action AlertsChanged;

        public AlertService(ISynchronizeInvoke uiInvoker) {
            _uiInvoker = uiInvoker;
            _pipeName = IpcProtocol.GetPipeName();
            _pipeSecurity = IpcProtocol.BuildPipeSecurity();
        }

        public string PipeName {
            get { return _pipeName; }
        }

        public void Start() {
            if (_serverThread != null || _disposed) return;
            _stopping = false;
            _serverThread = new Thread(ServerLoop);
            _serverThread.IsBackground = true;
            _serverThread.Name = "PersonalHub.IpcServer";
            _serverThread.Start();
        }

        public int AlertCount {
            get {
                lock (_lock) {
                    return _alerts.Count;
                }
            }
        }

        public int ErrorCount {
            get {
                lock (_lock) {
                    int count = 0;
                    for (int i = 0; i < _alerts.Count; i++) {
                        if (_alerts[i].Kind == AlertKind.Error) count++;
                    }
                    return count;
                }
            }
        }

        public int DoneCount {
            get {
                lock (_lock) {
                    int count = 0;
                    for (int i = 0; i < _alerts.Count; i++) {
                        if (_alerts[i].Kind == AlertKind.Done) count++;
                    }
                    return count;
                }
            }
        }

        public void GetCounts(out int errorCount, out int doneCount) {
            lock (_lock) {
                int err = 0;
                int done = 0;
                for (int i = 0; i < _alerts.Count; i++) {
                    if (_alerts[i].Kind == AlertKind.Error) {
                        err++;
                    } else {
                        done++;
                    }
                }
                errorCount = err;
                doneCount = done;
            }
        }

        public AlertEntry[] GetAlertsSnapshot() {
            lock (_lock) {
                return _alerts.ToArray();
            }
        }

        public AlertEntry GetLatestAlert() {
            lock (_lock) {
                if (_alerts.Count == 0) return null;
                return _alerts[_alerts.Count - 1];
            }
        }

        public AlertEntry GetLatestByKind(AlertKind kind) {
            lock (_lock) {
                for (int i = _alerts.Count - 1; i >= 0; i--) {
                    if (_alerts[i].Kind == kind) {
                        return _alerts[i];
                    }
                }
                return null;
            }
        }

        public void AddAlert(string source, string message) {
            AddNotice(AlertKind.Error, source, message);
        }

        public void AddDone(string source, string message) {
            AddNotice(AlertKind.Done, source, message);
        }

        public void AddNotice(AlertKind kind, string source, string message) {
            var entry = new AlertEntry(DateTime.Now, kind, source, message);
            lock (_lock) {
                _alerts.Add(entry);
                while (_alerts.Count > MaxAlerts) {
                    // 满上限时优先淘汰最旧的“完成”记录，避免高频完成通知顶掉未读报错
                    int evictIndex = -1;
                    for (int i = 0; i < _alerts.Count; i++) {
                        if (_alerts[i].Kind == AlertKind.Done) {
                            evictIndex = i;
                            break;
                        }
                    }
                    _alerts.RemoveAt(evictIndex >= 0 ? evictIndex : 0);
                }
            }
            RaiseAlertsChanged();
        }

        public int RemoveAlerts(IEnumerable<AlertEntry> entriesToRemove) {
            if (entriesToRemove == null) return 0;
            var targets = new HashSet<AlertEntry>(entriesToRemove);
            if (targets.Count == 0) return 0;

            int removed;
            lock (_lock) {
                removed = _alerts.RemoveAll(e => targets.Contains(e));
            }
            if (removed > 0) {
                RaiseAlertsChanged();
            }
            return removed;
        }

        public void ClearAlerts() {
            ClearAlerts(null);
        }

        public void ClearAlerts(AlertKind? kindFilter) {
            bool changed;
            lock (_lock) {
                if (!kindFilter.HasValue) {
                    changed = _alerts.Count > 0;
                    _alerts.Clear();
                } else {
                    AlertKind target = kindFilter.Value;
                    changed = _alerts.RemoveAll(e => e.Kind == target) > 0;
                }
            }
            if (changed) {
                RaiseAlertsChanged();
            }
        }

        public static bool TryParseClearScope(string scope, out AlertKind? kindFilter) {
            kindFilter = null;
            if (string.IsNullOrWhiteSpace(scope)) return true;
            string s = scope.Trim().ToLowerInvariant();
            if (s == "all") {
                kindFilter = null;
                return true;
            }
            if (s == "error" || s == "alert") {
                kindFilter = AlertKind.Error;
                return true;
            }
            if (s == "done" || s == "complete") {
                kindFilter = AlertKind.Done;
                return true;
            }
            return false;
        }

        private void RaiseAlertsChanged() {
            var handler = AlertsChanged;
            if (handler == null) return;
            if (_uiInvoker != null && _uiInvoker.InvokeRequired) {
                try {
                    _uiInvoker.BeginInvoke((Action)(() => {
                        if (!_disposed) handler();
                    }), null);
                } catch {
                }
            } else {
                handler();
            }
        }

        private void ServerLoop() {
            while (!_stopping) {
                NamedPipeServerStream server = null;
                try {
                    server = new NamedPipeServerStream(
                        _pipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.None,
                        4096,
                        4096,
                        _pipeSecurity
                    );
                    server.WaitForConnection();
                    if (_stopping) break;
                    HandleClient(server);
                } catch {
                    if (_stopping) break;
                    Thread.Sleep(100);
                } finally {
                    if (server != null) {
                        try { server.Dispose(); } catch { }
                    }
                }
            }
        }

        private void HandleClient(NamedPipeServerStream stream) {
            using (var reader = new BinaryReader(stream, Encoding.UTF8, true))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true)) {
                byte version = reader.ReadByte();
                if (version != IpcProtocol.Version) {
                    writer.Write(IpcProtocol.StatusError);
                    writer.Write("Unsupported protocol version");
                    writer.Flush();
                    return;
                }

                string cmd = reader.ReadString();
                string source = reader.ReadString();
                string message = reader.ReadString();

                if (string.Equals(cmd, IpcProtocol.CmdAlert, StringComparison.OrdinalIgnoreCase)) {
                    if (string.IsNullOrWhiteSpace(message)) {
                        writer.Write(IpcProtocol.StatusError);
                        writer.Write("Empty alert message");
                    } else {
                        AddAlert(source, message);
                        writer.Write(IpcProtocol.StatusOk);
                        writer.Write("OK");
                    }
                } else if (string.Equals(cmd, IpcProtocol.CmdDone, StringComparison.OrdinalIgnoreCase)) {
                    if (string.IsNullOrWhiteSpace(message)) {
                        writer.Write(IpcProtocol.StatusError);
                        writer.Write("Empty done message");
                    } else {
                        AddDone(source, message);
                        writer.Write(IpcProtocol.StatusOk);
                        writer.Write("OK");
                    }
                } else if (string.Equals(cmd, IpcProtocol.CmdClear, StringComparison.OrdinalIgnoreCase)) {
                    AlertKind? kindFilter;
                    if (!TryParseClearScope(message, out kindFilter)) {
                        writer.Write(IpcProtocol.StatusError);
                        writer.Write("Invalid clear scope: " + message);
                    } else {
                        ClearAlerts(kindFilter);
                        writer.Write(IpcProtocol.StatusOk);
                        writer.Write("OK");
                    }
                } else if (string.Equals(cmd, IpcProtocol.CmdPing, StringComparison.OrdinalIgnoreCase)) {
                    writer.Write(IpcProtocol.StatusOk);
                    writer.Write("PONG");
                } else {
                    writer.Write(IpcProtocol.StatusUnknown);
                    writer.Write("Unknown command: " + cmd);
                }
                writer.Flush();
                try { stream.WaitForPipeDrain(); } catch { }
            }
        }

        public static int SendCommand(string command, string source, string message, int timeoutMs) {
            string pipeName = IpcProtocol.GetPipeName();
            try {
                using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut)) {
                    client.Connect(timeoutMs);
                    using (var writer = new BinaryWriter(client, Encoding.UTF8, true))
                    using (var reader = new BinaryReader(client, Encoding.UTF8, true)) {
                        writer.Write(IpcProtocol.Version);
                        writer.Write(command ?? string.Empty);
                        writer.Write(source ?? string.Empty);
                        writer.Write(message ?? string.Empty);
                        writer.Flush();
                        client.WaitForPipeDrain();

                        byte status = reader.ReadByte();
                        reader.ReadString();
                        return status == IpcProtocol.StatusOk ? 0 : 1;
                    }
                }
            } catch {
                return 1;
            }
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            _stopping = true;

            if (_serverThread != null && _serverThread.IsAlive) {
                // 发起一次自连接以立刻解除 WaitForConnection 阻塞
                try {
                    using (var wake = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut)) {
                        wake.Connect(200);
                    }
                } catch {
                }
                _serverThread.Join(500);
            }
        }
    }
}
