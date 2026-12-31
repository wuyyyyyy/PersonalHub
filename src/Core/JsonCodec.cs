using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PersonalHub.Core {
    /// <summary>
    /// 零第三方依赖的通用轻量 JSON 编解码器（供 OCR 与本机 HTTP 通知等模块共享）。
    /// </summary>
    internal static class JsonCodec {
        public static object Parse(string json) {
            var parser = new Parser(json ?? string.Empty);
            return parser.ParseValue();
        }

        public static double GetDouble(Dictionary<string, object> dict, string key, double fallback) {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val is double) {
                return (double)val;
            }
            return fallback;
        }

        public static string GetStringIgnoreCase(Dictionary<string, object> dict, string key) {
            if (dict == null || string.IsNullOrEmpty(key)) return null;
            object val;
            if (dict.TryGetValue(key, out val)) {
                return ValueToString(val);
            }
            foreach (KeyValuePair<string, object> kv in dict) {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) {
                    return ValueToString(kv.Value);
                }
            }
            return null;
        }

        private static string ValueToString(object val) {
            if (val == null) return null;
            string s = val as string;
            if (s != null) return s;
            if (val is bool) return ((bool)val) ? "true" : "false";
            if (val is double) return ((double)val).ToString(CultureInfo.InvariantCulture);
            return val.ToString();
        }

        public static string EscapeString(string s) {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++) {
                char c = s[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20) sb.AppendFormat("\\u{0:X4}", (int)c);
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private sealed class Parser {
            private readonly string _s;
            private int _pos;

            public Parser(string s) {
                _s = s;
            }

            private void SkipWs() {
                while (_pos < _s.Length && char.IsWhiteSpace(_s[_pos])) _pos++;
            }

            public object ParseValue() {
                SkipWs();
                if (_pos >= _s.Length) return null;
                char c = _s[_pos];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't' && MatchLiteral("true")) return true;
                if (c == 'f' && MatchLiteral("false")) return false;
                if (c == 'n' && MatchLiteral("null")) return null;
                return ParseNumber();
            }

            private bool MatchLiteral(string lit) {
                if (_pos + lit.Length > _s.Length) return false;
                for (int i = 0; i < lit.Length; i++) {
                    if (_s[_pos + i] != lit[i]) return false;
                }
                _pos += lit.Length;
                return true;
            }

            private Dictionary<string, object> ParseObject() {
                var dict = new Dictionary<string, object>();
                _pos++; // '{'
                SkipWs();
                if (_pos < _s.Length && _s[_pos] == '}') {
                    _pos++;
                    return dict;
                }
                while (_pos < _s.Length) {
                    SkipWs();
                    string key = ParseString();
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ':') _pos++;
                    object val = ParseValue();
                    dict[key] = val;
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ',') {
                        _pos++;
                        continue;
                    }
                    if (_pos < _s.Length && _s[_pos] == '}') {
                        _pos++;
                        break;
                    }
                    break;
                }
                return dict;
            }

            private List<object> ParseArray() {
                var list = new List<object>();
                _pos++; // '['
                SkipWs();
                if (_pos < _s.Length && _s[_pos] == ']') {
                    _pos++;
                    return list;
                }
                while (_pos < _s.Length) {
                    list.Add(ParseValue());
                    SkipWs();
                    if (_pos < _s.Length && _s[_pos] == ',') {
                        _pos++;
                        continue;
                    }
                    if (_pos < _s.Length && _s[_pos] == ']') {
                        _pos++;
                        break;
                    }
                    break;
                }
                return list;
            }

            private string ParseString() {
                if (_pos >= _s.Length || _s[_pos] != '"') return string.Empty;
                _pos++; // '"'
                var sb = new StringBuilder();
                while (_pos < _s.Length) {
                    char c = _s[_pos++];
                    if (c == '"') break;
                    if (c == '\\' && _pos < _s.Length) {
                        char esc = _s[_pos++];
                        switch (esc) {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_pos + 4 <= _s.Length) {
                                    string hex = _s.Substring(_pos, 4);
                                    ushort code;
                                    if (ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) {
                                        sb.Append((char)code);
                                    }
                                    _pos += 4;
                                }
                                break;
                            default:
                                sb.Append(esc);
                                break;
                        }
                    } else {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            private double ParseNumber() {
                int start = _pos;
                while (_pos < _s.Length) {
                    char c = _s[_pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') {
                        _pos++;
                    } else {
                        break;
                    }
                }
                string token = _s.Substring(start, _pos - start);
                double val;
                return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out val) ? val : 0.0;
            }
        }
    }
}
