using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PersonalHub.Core.Hotkeys {
    internal enum HotkeyScope {
        Global,
        DynamicGlobal,
        Local
    }

    internal struct HotkeyBinding : IEquatable<HotkeyBinding> {
        public const uint ModAlt = 0x0001;
        public const uint ModControl = 0x0002;
        public const uint ModShift = 0x0004;
        public const uint ModWin = 0x0008;

        public uint Modifiers { get; private set; }
        public Keys Key { get; private set; }

        public HotkeyBinding(uint modifiers, Keys key) : this() {
            Modifiers = modifiers;
            Key = NormalizeKey(key);
        }

        public bool IsValid {
            get { return Key != Keys.None; }
        }

        public bool IsStandaloneShift {
            get { return Modifiers == 0 && Key == Keys.ShiftKey; }
        }

        public static Keys NormalizeKey(Keys key) {
            Keys k = key & Keys.KeyCode;
            if (k == Keys.LShiftKey || k == Keys.RShiftKey) return Keys.ShiftKey;
            if (k == Keys.Snapshot) return Keys.PrintScreen;
            return k;
        }

        public bool Matches(KeyEventArgs e) {
            if (e == null || !IsValid) return false;
            Keys k = NormalizeKey(e.KeyCode);

            if (IsStandaloneShift) {
                return k == Keys.ShiftKey && !e.Control && !e.Alt;
            }

            uint mods = 0;
            if (e.Control) mods |= ModControl;
            if (e.Alt) mods |= ModAlt;
            if (e.Shift) mods |= ModShift;
            return mods == Modifiers && k == Key;
        }

        public string ToConfigString() {
            if (IsStandaloneShift) return "Shift";
            var parts = new List<string>();
            if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((Modifiers & ModShift) != 0) parts.Add("Shift");
            if ((Modifiers & ModWin) != 0) parts.Add("Win");
            parts.Add(FormatKeyName(Key));
            return string.Join("+", parts.ToArray());
        }

        public string ToDisplayString() {
            if (IsStandaloneShift) return "Shift";
            var parts = new List<string>();
            if ((Modifiers & ModControl) != 0) parts.Add("Ctrl");
            if ((Modifiers & ModAlt) != 0) parts.Add("Alt");
            if ((Modifiers & ModShift) != 0) parts.Add("Shift");
            if ((Modifiers & ModWin) != 0) parts.Add("Win");
            parts.Add(FormatKeyName(Key));
            return string.Join(" + ", parts.ToArray());
        }

        private static string FormatKeyName(Keys key) {
            if (key >= Keys.D0 && key <= Keys.D9) {
                return ((int)(key - Keys.D0)).ToString();
            }
            if (key == Keys.Escape) return "Esc";
            if (key == Keys.Return) return "Enter";
            if (key == Keys.Back) return "Backspace";
            if (key == Keys.Space) return "Space";
            if (key == Keys.ShiftKey) return "Shift";
            if (key == Keys.PrintScreen || key == Keys.Snapshot) return "PrintScreen";
            if (key == Keys.Oemtilde) return "`";
            if (key == Keys.OemMinus) return "-";
            if (key == Keys.Oemplus) return "=";
            if (key == Keys.OemOpenBrackets) return "[";
            if (key == Keys.OemCloseBrackets) return "]";
            if (key == Keys.OemPipe || key == Keys.Oem5) return "\\";
            if (key == Keys.OemSemicolon) return ";";
            if (key == Keys.OemQuotes) return "'";
            if (key == Keys.Oemcomma) return ",";
            if (key == Keys.OemPeriod) return ".";
            if (key == Keys.OemQuestion) return "/";
            return key.ToString();
        }

        public static bool TryParse(string text, out HotkeyBinding binding) {
            binding = default(HotkeyBinding);
            if (string.IsNullOrWhiteSpace(text)) return false;

            string trimmed = text.Trim();
            if (string.Equals(trimmed, "shift", StringComparison.OrdinalIgnoreCase)) {
                binding = new HotkeyBinding(0, Keys.ShiftKey);
                return true;
            }

            string[] tokens = trimmed.Split('+');
            uint mods = 0;
            Keys key = Keys.None;

            for (int i = 0; i < tokens.Length; i++) {
                string t = tokens[i].Trim();
                if (string.IsNullOrEmpty(t)) continue;
                string lower = t.ToLowerInvariant();
                if (lower == "ctrl" || lower == "control") {
                    mods |= ModControl;
                } else if (lower == "alt" || lower == "menu") {
                    mods |= ModAlt;
                } else if (lower == "shift") {
                    mods |= ModShift;
                } else if (lower == "win" || lower == "lwin" || lower == "rwin") {
                    mods |= ModWin;
                } else {
                    if (key != Keys.None) return false;
                    if (t.Length == 1 && t[0] >= '0' && t[0] <= '9') {
                        key = Keys.D0 + (t[0] - '0');
                    } else if (lower == "esc" || lower == "escape") {
                        key = Keys.Escape;
                    } else if (lower == "enter" || lower == "return") {
                        key = Keys.Return;
                    } else if (lower == "backspace" || lower == "back") {
                        key = Keys.Back;
                    } else if (lower == "space") {
                        key = Keys.Space;
                    } else if (lower == "printscreen" || lower == "prtsc") {
                        key = Keys.PrintScreen;
                    } else if (t == "`") {
                        key = Keys.Oemtilde;
                    } else if (t == "-") {
                        key = Keys.OemMinus;
                    } else if (t == "=") {
                        key = Keys.Oemplus;
                    } else if (t == "[") {
                        key = Keys.OemOpenBrackets;
                    } else if (t == "]") {
                        key = Keys.OemCloseBrackets;
                    } else if (t == "\\") {
                        key = Keys.OemPipe;
                    } else if (t == ";") {
                        key = Keys.OemSemicolon;
                    } else if (t == "'") {
                        key = Keys.OemQuotes;
                    } else if (t == ",") {
                        key = Keys.Oemcomma;
                    } else if (t == ".") {
                        key = Keys.OemPeriod;
                    } else if (t == "/") {
                        key = Keys.OemQuestion;
                    } else {
                        Keys parsed;
                        if (!Enum.TryParse(t, true, out parsed) || parsed == Keys.None) {
                            return false;
                        }
                        key = NormalizeKey(parsed);
                    }
                }
            }

            if (key == Keys.None || IsModifierKey(key)) return false;
            binding = new HotkeyBinding(mods, key);
            return true;
        }

        public static bool IsModifierKey(Keys key) {
            Keys k = key & Keys.KeyCode;
            return k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey ||
                   k == Keys.Menu || k == Keys.LMenu || k == Keys.RMenu ||
                   k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey ||
                   k == Keys.LWin || k == Keys.RWin;
        }

        public static bool IsStandaloneGlobalAllowed(Keys key) {
            Keys k = key & Keys.KeyCode;
            return (k >= Keys.F1 && k <= Keys.F24) ||
                   k == Keys.PrintScreen ||
                   k == Keys.Pause ||
                   k == Keys.Scroll;
        }

        public bool Equals(HotkeyBinding other) {
            return Modifiers == other.Modifiers && Key == other.Key;
        }

        public override bool Equals(object obj) {
            if (obj is HotkeyBinding) return Equals((HotkeyBinding)obj);
            return false;
        }

        public override int GetHashCode() {
            return ((int)Modifiers << 16) ^ (int)Key;
        }
    }

    internal sealed class HotkeyInfo {
        public string Id { get; private set; }
        public string Category { get; private set; }
        public string Description { get; private set; }
        public HotkeyScope Scope { get; private set; }
        public string ScopeGroup { get; private set; }
        public HotkeyBinding DefaultBinding { get; private set; }
        public HotkeyBinding CurrentBinding { get; private set; }
        public bool IsRegistered { get; private set; }

        public HotkeyInfo(
            string id,
            string category,
            string description,
            HotkeyScope scope,
            string scopeGroup,
            HotkeyBinding defaultBinding,
            HotkeyBinding currentBinding,
            bool isRegistered
        ) {
            Id = id;
            Category = category;
            Description = description;
            Scope = scope;
            ScopeGroup = scopeGroup;
            DefaultBinding = defaultBinding;
            CurrentBinding = currentBinding;
            IsRegistered = isRegistered;
        }
    }

    internal sealed class HotkeyManager : NativeWindow, IDisposable {
        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_NOREPEAT = 0x4000;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private sealed class Registration {
            public int NumericId;
            public string Id;
            public string Category;
            public string Description;
            public HotkeyScope Scope;
            public string ScopeGroup;
            public HotkeyBinding DefaultBinding;
            public HotkeyBinding CurrentBinding;
            public bool IsRegistered;
            public Action Callback;
        }

        private sealed class TempRegistration {
            public int NumericId;
            public uint Modifiers;
            public Keys Key;
            public Action Callback;
        }

        private readonly string _configPath;
        private readonly Dictionary<string, HotkeyBinding> _savedBindings = new Dictionary<string, HotkeyBinding>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Registration> _byId = new Dictionary<string, Registration>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Registration> _ordered = new List<Registration>();
        private readonly Dictionary<int, Action> _callbacks = new Dictionary<int, Action>();
        private readonly Dictionary<int, TempRegistration> _tempRegs = new Dictionary<int, TempRegistration>();

        private int _nextId = 1;
        private int _suspendDepth;
        private bool _disposed;

        public event Action BindingsChanged;

        public string ConfigPath {
            get { return _configPath; }
        }

        public HotkeyManager(string configPath) {
            _configPath = configPath;
            CreateHandle(new CreateParams());
            LoadConfig();
        }

        public HotkeyInfo Register(
            string id,
            string category,
            string description,
            HotkeyBinding defaultBinding,
            Action callback
        ) {
            return RegisterCore(id, category, description, HotkeyScope.Global, "global", defaultBinding, callback);
        }

        public HotkeyInfo RegisterDynamicGlobal(
            string id,
            string category,
            string description,
            HotkeyBinding defaultBinding
        ) {
            return RegisterCore(
                id,
                category,
                description,
                HotkeyScope.DynamicGlobal,
                string.IsNullOrWhiteSpace(category) ? "global" : category,
                defaultBinding,
                null
            );
        }

        public HotkeyInfo RegisterLocal(
            string id,
            string scopeGroup,
            string category,
            string description,
            HotkeyBinding defaultBinding
        ) {
            return RegisterCore(id, category, description, HotkeyScope.Local, scopeGroup ?? category, defaultBinding, null);
        }

        private HotkeyInfo RegisterCore(
            string id,
            string category,
            string description,
            HotkeyScope scope,
            string scopeGroup,
            HotkeyBinding defaultBinding,
            Action callback
        ) {
            if (string.IsNullOrWhiteSpace(id)) {
                throw new ArgumentException("Hotkey id cannot be empty.", "id");
            }

            Registration existing;
            if (_byId.TryGetValue(id, out existing)) {
                if (existing.Scope == HotkeyScope.Global) {
                    UnregisterInternal(existing.NumericId);
                    _callbacks.Remove(existing.NumericId);
                }
                _byId.Remove(id);
                _ordered.Remove(existing);
            }

            HotkeyBinding binding;
            if (!_savedBindings.TryGetValue(id, out binding) || !IsBindingValidForScope(binding, scope)) {
                binding = defaultBinding;
            }

            int numId = (scope == HotkeyScope.Global) ? (_nextId++) : 0;
            var reg = new Registration {
                NumericId = numId,
                Id = id,
                Category = category,
                Description = description,
                Scope = scope,
                ScopeGroup = scopeGroup,
                DefaultBinding = defaultBinding,
                CurrentBinding = binding,
                Callback = callback
            };

            if (scope == HotkeyScope.Global) {
                _callbacks[numId] = callback;
                if (_suspendDepth == 0) {
                    reg.IsRegistered = RegisterInternal(numId, binding);
                }
            } else {
                reg.IsRegistered = true;
            }

            _byId[id] = reg;
            _ordered.Add(reg);

            RaiseBindingsChanged();
            return ToInfo(reg);
        }

        private static bool IsBindingValidForScope(HotkeyBinding binding, HotkeyScope scope) {
            if (!binding.IsValid) return false;
            if (scope == HotkeyScope.Global) {
                if (binding.IsStandaloneShift) return false;
                return binding.Modifiers != 0 || HotkeyBinding.IsStandaloneGlobalAllowed(binding.Key);
            }
            if (scope == HotkeyScope.DynamicGlobal) {
                return !binding.IsStandaloneShift;
            }
            return true;
        }

        public bool TryRebind(string id, HotkeyBinding newBinding, out string errorMessage) {
            errorMessage = null;
            Registration reg;
            if (!_byId.TryGetValue(id, out reg)) {
                errorMessage = "找不到对应的热键项。";
                return false;
            }

            if (!IsBindingValidForScope(newBinding, reg.Scope)) {
                errorMessage = "当前快捷键不适用于该作用域。";
                return false;
            }

            // 同作用域冲突检测：常驻全局与所有全局/动态全局互斥；动态全局与局部热键各自按 ScopeGroup 组内互斥
            for (int i = 0; i < _ordered.Count; i++) {
                Registration other = _ordered[i];
                if (string.Equals(other.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                if (!HasConflictScope(reg, other)) continue;
                if (other.CurrentBinding.Equals(newBinding)) {
                    errorMessage = string.Format("热键 {0} 已被“{1} - {2}”占用。",
                        newBinding.ToDisplayString(), other.Category, other.Description);
                    return false;
                }
            }

            if (reg.CurrentBinding.Equals(newBinding) && reg.IsRegistered) {
                return true;
            }

            if (reg.Scope == HotkeyScope.Global) {
                HotkeyBinding oldBinding = reg.CurrentBinding;
                bool oldWasRegistered = reg.IsRegistered;

                if (_suspendDepth == 0) {
                    if (oldWasRegistered) {
                        UnregisterInternal(reg.NumericId);
                    }

                    bool ok = RegisterInternal(reg.NumericId, newBinding);
                    if (!ok) {
                        reg.IsRegistered = oldWasRegistered && RegisterInternal(reg.NumericId, oldBinding);
                        errorMessage = string.Format(
                            "热键 {0} 注册失败，可能已被其他程序占用。{1}",
                            newBinding.ToDisplayString(),
                            reg.IsRegistered ? "已保留原热键。" : string.Empty
                        );
                        RaiseBindingsChanged();
                        return false;
                    }
                    reg.IsRegistered = true;
                }
            } else {
                reg.IsRegistered = true;
            }

            reg.CurrentBinding = newBinding;
            _savedBindings[id] = newBinding;
            SaveConfig();
            RaiseBindingsChanged();
            return true;
        }

        private static bool HasConflictScope(Registration a, Registration b) {
            // 常驻全局热键与任何常驻全局、动态全局热键互斥（防止运行期动态注册被常驻热键抢占）
            if (a.Scope == HotkeyScope.Global) {
                return b.Scope == HotkeyScope.Global || b.Scope == HotkeyScope.DynamicGlobal;
            }
            if (b.Scope == HotkeyScope.Global) {
                return a.Scope == HotkeyScope.DynamicGlobal;
            }
            // 动态全局热键仅在同一模块/作用域组内互斥（如录屏的暂停与停止）；跨模块临时急停键（如连点与模拟键入均用 Esc）互不冲突
            if (a.Scope == HotkeyScope.DynamicGlobal && b.Scope == HotkeyScope.DynamicGlobal) {
                return string.Equals(a.ScopeGroup, b.ScopeGroup, StringComparison.OrdinalIgnoreCase);
            }
            // 窗口内局部热键仅在同一作用域组内互斥
            if (a.Scope == HotkeyScope.Local && b.Scope == HotkeyScope.Local) {
                return string.Equals(a.ScopeGroup, b.ScopeGroup, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        public bool ResetToDefault(string id, out string errorMessage) {
            errorMessage = null;
            Registration reg;
            if (!_byId.TryGetValue(id, out reg)) {
                errorMessage = "找不到对应的热键项。";
                return false;
            }
            return TryRebind(id, reg.DefaultBinding, out errorMessage);
        }

        public HotkeyInfo GetInfo(string id) {
            Registration reg;
            if (_byId.TryGetValue(id, out reg)) {
                return ToInfo(reg);
            }
            return null;
        }

        public HotkeyBinding GetBinding(string id) {
            Registration reg;
            if (_byId.TryGetValue(id, out reg)) {
                return reg.CurrentBinding;
            }
            return default(HotkeyBinding);
        }

        public bool Matches(string id, KeyEventArgs e) {
            Registration reg;
            if (_byId.TryGetValue(id, out reg)) {
                return reg.CurrentBinding.Matches(e);
            }
            return false;
        }

        public bool HasAnyLocalBindingInScope(string scopeGroup, KeyEventArgs e) {
            for (int i = 0; i < _ordered.Count; i++) {
                Registration r = _ordered[i];
                if (r.Scope == HotkeyScope.Local &&
                    string.Equals(r.ScopeGroup, scopeGroup, StringComparison.OrdinalIgnoreCase) &&
                    r.CurrentBinding.Matches(e)) {
                    return true;
                }
            }
            return false;
        }

        public HotkeyInfo[] GetAllInfos() {
            var list = new HotkeyInfo[_ordered.Count];
            for (int i = 0; i < _ordered.Count; i++) {
                list[i] = ToInfo(_ordered[i]);
            }
            return list;
        }

        public void Suspend() {
            _suspendDepth++;
            if (_suspendDepth == 1) {
                for (int i = 0; i < _ordered.Count; i++) {
                    if (_ordered[i].Scope == HotkeyScope.Global && _ordered[i].IsRegistered) {
                        UnregisterInternal(_ordered[i].NumericId);
                    }
                }
                foreach (var kv in _tempRegs) {
                    UnregisterInternal(kv.Key);
                }
            }
        }

        public void Resume() {
            if (_suspendDepth <= 0) return;
            _suspendDepth--;
            if (_suspendDepth == 0) {
                for (int i = 0; i < _ordered.Count; i++) {
                    Registration reg = _ordered[i];
                    if (reg.Scope == HotkeyScope.Global) {
                        reg.IsRegistered = RegisterInternal(reg.NumericId, reg.CurrentBinding);
                    }
                }
                foreach (var kv in _tempRegs) {
                    RegisterInternal(kv.Key, new HotkeyBinding(kv.Value.Modifiers, kv.Value.Key));
                }
                RaiseBindingsChanged();
            }
        }

        public int TryRegisterTemporary(uint modifiers, Keys key, Action callback) {
            int numId = _nextId++;
            bool ok = true;
            if (_suspendDepth == 0) {
                ok = RegisterInternal(numId, new HotkeyBinding(modifiers, key));
            }
            if (!ok) return 0;

            _tempRegs[numId] = new TempRegistration {
                NumericId = numId,
                Modifiers = modifiers,
                Key = key & Keys.KeyCode,
                Callback = callback
            };
            _callbacks[numId] = callback;
            return numId;
        }

        public void UnregisterTemporary(int token) {
            if (token <= 0) return;
            if (_tempRegs.Remove(token)) {
                _callbacks.Remove(token);
                if (_suspendDepth == 0) {
                    UnregisterInternal(token);
                }
            }
        }

        private bool RegisterInternal(int numId, HotkeyBinding binding) {
            if (Handle == IntPtr.Zero || _disposed || !binding.IsValid || binding.IsStandaloneShift) return false;
            return RegisterHotKey(Handle, numId, binding.Modifiers | MOD_NOREPEAT, (uint)binding.Key);
        }

        private void UnregisterInternal(int numId) {
            if (Handle == IntPtr.Zero || numId <= 0) return;
            UnregisterHotKey(Handle, numId);
        }

        protected override void WndProc(ref Message m) {
            if (m.Msg == WM_HOTKEY) {
                int id = m.WParam.ToInt32();
                Action cb;
                if (_callbacks.TryGetValue(id, out cb) && cb != null) {
                    cb();
                }
            }
            base.WndProc(ref m);
        }

        private void LoadConfig() {
            _savedBindings.Clear();
            if (string.IsNullOrEmpty(_configPath) || !File.Exists(_configPath)) return;
            try {
                string[] lines = File.ReadAllLines(_configPath, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++) {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string id = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    HotkeyBinding binding;
                    if (HotkeyBinding.TryParse(val, out binding)) {
                        _savedBindings[id] = binding;
                    }
                }
            } catch {
            }
        }

        private void SaveConfig() {
            if (string.IsNullOrEmpty(_configPath)) return;
            try {
                string dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) {
                    Directory.CreateDirectory(dir);
                }
                var sb = new StringBuilder();
                sb.AppendLine("# PersonalHub hotkeys configuration");
                for (int i = 0; i < _ordered.Count; i++) {
                    Registration reg = _ordered[i];
                    sb.Append(reg.Id);
                    sb.Append('=');
                    sb.AppendLine(reg.CurrentBinding.ToConfigString());
                }
                File.WriteAllText(_configPath, sb.ToString(), Encoding.UTF8);
            } catch {
            }
        }

        private static HotkeyInfo ToInfo(Registration reg) {
            return new HotkeyInfo(
                reg.Id,
                reg.Category,
                reg.Description,
                reg.Scope,
                reg.ScopeGroup,
                reg.DefaultBinding,
                reg.CurrentBinding,
                reg.IsRegistered
            );
        }

        private void RaiseBindingsChanged() {
            var handler = BindingsChanged;
            if (handler != null) handler();
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            if (Handle != IntPtr.Zero) {
                for (int i = 0; i < _ordered.Count; i++) {
                    if (_ordered[i].Scope == HotkeyScope.Global) {
                        UnregisterInternal(_ordered[i].NumericId);
                    }
                }
                foreach (var kv in _tempRegs) {
                    UnregisterInternal(kv.Key);
                }
                _tempRegs.Clear();
                _callbacks.Clear();
                DestroyHandle();
            }
        }
    }
}
