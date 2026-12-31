using System.Collections.Generic;
using PersonalHub.Core;

namespace PersonalHub.Modules.Ocr {
    /// <summary>
    /// 转发至 PersonalHub.Core.JsonCodec，保持 OCR 模块内部调用兼容。
    /// </summary>
    internal static class OcrJsonCodec {
        public static object Parse(string json) {
            return JsonCodec.Parse(json);
        }

        public static double GetDouble(Dictionary<string, object> dict, string key, double fallback) {
            return JsonCodec.GetDouble(dict, key, fallback);
        }

        public static string EscapeString(string s) {
            return JsonCodec.EscapeString(s);
        }
    }
}
