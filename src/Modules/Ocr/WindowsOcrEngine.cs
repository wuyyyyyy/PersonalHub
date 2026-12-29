using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace PersonalHub.Modules.Ocr {
    /// <summary>
    /// 系统内置 Windows.Media.Ocr 引擎（零外部依赖最终兜底，附带深色模式反色与小图放大预处理）。
    /// </summary>
    internal sealed class WindowsOcrEngine : IOcrEngine {
        public string DisplayName {
            get { return "Windows OCR"; }
        }

        public bool IsAvailable {
            get { return CreateEngine() != null; }
        }

        public string Recognize(Bitmap source) {
            OcrEngine engine = CreateEngine();
            if (engine == null) {
                throw new InvalidOperationException("当前系统未安装可用的 Windows OCR 语言包。");
            }

            uint maxDim = OcrEngine.MaxImageDimension;
            bool isDarkMode = IsDarkBackground(source);

            float scale = 1f;
            if (isDarkMode || source.Height < 52) {
                scale = 2.0f;
            }
            if (source.Width * scale > maxDim || source.Height * scale > maxDim) {
                scale = Math.Min((float)maxDim / source.Width, (float)maxDim / source.Height);
            }

            int pad = isDarkMode ? 20 : 12;
            int scaledW = Math.Max(1, (int)Math.Round(source.Width * scale));
            int scaledH = Math.Max(1, (int)Math.Round(source.Height * scale));
            if (scaledW + pad * 2 > maxDim || scaledH + pad * 2 > maxDim) {
                pad = 0;
            }

            using (Bitmap prepared = BuildPreparedBitmap(source, scaledW, scaledH, pad, isDarkMode, scale)) {
                byte[] pngBytes;
                using (var ms = new MemoryStream()) {
                    prepared.Save(ms, ImageFormat.Png);
                    pngBytes = ms.ToArray();
                }

                using (var ras = new InMemoryRandomAccessStream()) {
                    using (var writer = new DataWriter(ras.GetOutputStreamAt(0))) {
                        writer.WriteBytes(pngBytes);
                        AwaitOp(writer.StoreAsync());
                        AwaitOp(writer.FlushAsync());
                        writer.DetachStream();
                    }

                    ras.Seek(0);
                    BitmapDecoder decoder = AwaitOp(BitmapDecoder.CreateAsync(ras));
                    using (SoftwareBitmap raw = AwaitOp(decoder.GetSoftwareBitmapAsync())) {
                        SoftwareBitmap bgra = raw;
                        bool disposeBgra = false;
                        if (raw.BitmapPixelFormat != BitmapPixelFormat.Bgra8 || raw.BitmapAlphaMode != BitmapAlphaMode.Premultiplied) {
                            bgra = SoftwareBitmap.Convert(raw, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                            disposeBgra = true;
                        }
                        try {
                            OcrResult result = AwaitOp(engine.RecognizeAsync(bgra));
                            return FormatResult(result);
                        } finally {
                            if (disposeBgra) bgra.Dispose();
                        }
                    }
                }
            }
        }

        private static Bitmap BuildPreparedBitmap(Bitmap source, int scaledW, int scaledH, int pad, bool isDarkMode, float scale) {
            using (var scaled = new Bitmap(scaledW, scaledH, PixelFormat.Format32bppArgb)) {
                using (Graphics g = Graphics.FromImage(scaled)) {
                    g.InterpolationMode = Math.Abs(scale - 1f) < 0.01f
                        ? InterpolationMode.NearestNeighbor
                        : InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    using (var attrs = new ImageAttributes()) {
                        attrs.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(
                            source,
                            new Rectangle(0, 0, scaledW, scaledH),
                            0, 0, source.Width, source.Height,
                            GraphicsUnit.Pixel,
                            attrs
                        );
                    }
                }

                if (isDarkMode) {
                    InvertDarkToLight(scaled, 0.55);
                }

                Color borderBg = isDarkMode ? Color.White : SampleEdgeColor(source);
                var result = new Bitmap(scaledW + pad * 2, scaledH + pad * 2, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(result)) {
                    g.Clear(borderBg);
                    g.DrawImageUnscaled(scaled, pad, pad);
                }
                return result;
            }
        }

        private static bool IsDarkBackground(Bitmap bmp) {
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try {
                int stride = Math.Abs(data.Stride);
                byte[] buf = new byte[stride * bmp.Height];
                Marshal.Copy(data.Scan0, buf, 0, buf.Length);

                int stepX = Math.Max(1, bmp.Width / 80);
                int stepY = Math.Max(1, bmp.Height / 80);
                long lumSum = 0;
                long samples = 0;

                for (int y = 0; y < bmp.Height; y += stepY) {
                    int row = y * stride;
                    for (int x = 0; x < bmp.Width; x += stepX) {
                        int idx = row + x * 4;
                        int lum = (buf[idx + 2] * 299 + buf[idx + 1] * 587 + buf[idx] * 114) / 1000;
                        lumSum += lum;
                        samples++;
                    }
                }
                return samples > 0 && (lumSum / samples) < 115;
            } finally {
                bmp.UnlockBits(data);
            }
        }

        private static void InvertDarkToLight(Bitmap bmp, double gamma) {
            byte[] lut = new byte[256];
            for (int i = 0; i < 256; i++) {
                double inv = (255.0 - i) / 255.0;
                double mapped = Math.Pow(inv, gamma);
                int v = (int)Math.Round(mapped * 255.0);
                if (v < 0) v = 0;
                if (v > 255) v = 255;
                lut[i] = (byte)v;
            }

            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try {
                int bytes = Math.Abs(data.Stride) * bmp.Height;
                byte[] buf = new byte[bytes];
                Marshal.Copy(data.Scan0, buf, 0, bytes);
                for (int i = 0; i < bytes; i += 4) {
                    int lum = (buf[i + 2] * 299 + buf[i + 1] * 587 + buf[i] * 114) / 1000;
                    byte v = lut[lum];
                    buf[i] = v;
                    buf[i + 1] = v;
                    buf[i + 2] = v;
                    buf[i + 3] = 255;
                }
                Marshal.Copy(buf, 0, data.Scan0, bytes);
            } finally {
                bmp.UnlockBits(data);
            }
        }

        private static T AwaitOp<T>(IAsyncOperation<T> op) {
            using (var done = new ManualResetEventSlim(false)) {
                op.Completed = (info, status) => done.Set();
                if (op.Status == AsyncStatus.Started) {
                    done.Wait();
                }
                if (op.Status == AsyncStatus.Completed) {
                    return op.GetResults();
                }
                if (op.Status == AsyncStatus.Canceled) {
                    throw new OperationCanceledException("OCR 操作被取消。");
                }
                Exception err = op.ErrorCode;
                throw err ?? new InvalidOperationException("OCR 异步操作失败。");
            }
        }

        private static Color SampleEdgeColor(Bitmap bmp) {
            Color c1 = bmp.GetPixel(0, 0);
            Color c2 = bmp.GetPixel(bmp.Width - 1, 0);
            Color c3 = bmp.GetPixel(0, bmp.Height - 1);
            Color c4 = bmp.GetPixel(bmp.Width - 1, bmp.Height - 1);
            return Color.FromArgb(
                255,
                (c1.R + c2.R + c3.R + c4.R) / 4,
                (c1.G + c2.G + c3.G + c4.G) / 4,
                (c1.B + c2.B + c3.B + c4.B) / 4
            );
        }

        private static OcrEngine CreateEngine() {
            try {
                var zh = new Language("zh-Hans-CN");
                OcrEngine engine = OcrEngine.TryCreateFromLanguage(zh);
                if (engine != null) return engine;
            } catch {
            }
            return OcrEngine.TryCreateFromUserProfileLanguages();
        }

        private static string FormatResult(OcrResult result) {
            if (result == null || result.Lines == null || result.Lines.Count == 0) {
                return string.Empty;
            }

            var items = new List<OcrTextBox>();
            for (int i = 0; i < result.Lines.Count; i++) {
                OcrLine line = result.Lines[i];
                if (line == null || line.Words == null) continue;
                for (int j = 0; j < line.Words.Count; j++) {
                    OcrWord wd = line.Words[j];
                    if (wd != null && !string.IsNullOrEmpty(wd.Text)) {
                        items.Add(new OcrTextBox {
                            X = wd.BoundingRect.X,
                            Y = wd.BoundingRect.Y,
                            Right = wd.BoundingRect.X + wd.BoundingRect.Width,
                            Height = wd.BoundingRect.Height,
                            Text = wd.Text
                        });
                    }
                }
            }
            return OcrTextFormatter.FormatByVisualRows(items);
        }
    }
}
