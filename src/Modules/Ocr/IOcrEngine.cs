using System.Drawing;

namespace PersonalHub.Modules.Ocr {
    internal sealed class OcrTextBox {
        public double X;
        public double Y;
        public double Right;
        public double Height;
        public string Text;
    }

    internal sealed class OcrOutput {
        public string Text { get; private set; }
        public string EngineName { get; private set; }

        public OcrOutput(string text, string engineName) {
            Text = text ?? string.Empty;
            EngineName = engineName ?? string.Empty;
        }
    }

    /// <summary>
    /// 离线 OCR 引擎统一接口：新增或替换本地 OCR 后端时只需实现本接口并在 OcrService 注册。
    /// </summary>
    internal interface IOcrEngine {
        string DisplayName { get; }
        bool IsAvailable { get; }
        string Recognize(Bitmap source);
    }
}
