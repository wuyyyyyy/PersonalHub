using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace PersonalHub.Modules.Ocr {
    /// <summary>
    /// 跨 OCR 引擎共用的视觉行聚类排版器与极小图放大辅助方法。
    /// </summary>
    internal static class OcrTextFormatter {
        public static byte[] EncodePngForOcr(Bitmap source, int minHeightForUpscale) {
            if (source.Height < minHeightForUpscale) {
                using (Bitmap scaled = UpscaleBitmap2x(source)) {
                    using (var ms = new MemoryStream()) {
                        scaled.Save(ms, ImageFormat.Png);
                        return ms.ToArray();
                    }
                }
            }
            using (var ms = new MemoryStream()) {
                source.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        public static void SavePngForOcr(Bitmap source, string filePath, int minHeightForUpscale) {
            if (source.Height < minHeightForUpscale) {
                using (Bitmap scaled = UpscaleBitmap2x(source)) {
                    scaled.Save(filePath, ImageFormat.Png);
                }
            } else {
                source.Save(filePath, ImageFormat.Png);
            }
        }

        private static Bitmap UpscaleBitmap2x(Bitmap source) {
            int w = Math.Max(1, source.Width * 2);
            int h = Math.Max(1, source.Height * 2);
            var scaled = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(scaled)) {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                using (var attrs = new ImageAttributes()) {
                    attrs.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(source, new Rectangle(0, 0, w, h), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
                }
            }
            return scaled;
        }

        public static string FormatByVisualRows(List<OcrTextBox> items) {
            if (items == null || items.Count == 0) return string.Empty;

            items.Sort((a, b) => a.Y.CompareTo(b.Y));

            var rows = new List<List<OcrTextBox>>();
            for (int i = 0; i < items.Count; i++) {
                OcrTextBox item = items[i];
                double cy = item.Y + item.Height * 0.5;
                List<OcrTextBox> matchedRow = null;

                for (int r = 0; r < rows.Count; r++) {
                    List<OcrTextBox> row = rows[r];
                    double rowCy = 0;
                    double rowH = 0;
                    for (int k = 0; k < row.Count; k++) {
                        rowCy += row[k].Y + row[k].Height * 0.5;
                        rowH += row[k].Height;
                    }
                    rowCy /= row.Count;
                    rowH /= row.Count;

                    if (Math.Abs(cy - rowCy) <= Math.Max(rowH, item.Height) * 0.60) {
                        matchedRow = row;
                        break;
                    }
                }

                if (matchedRow == null) {
                    matchedRow = new List<OcrTextBox>();
                    rows.Add(matchedRow);
                }
                matchedRow.Add(item);
            }

            rows.Sort((ra, rb) => GetRowAverageY(ra).CompareTo(GetRowAverageY(rb)));

            var sb = new StringBuilder();
            for (int r = 0; r < rows.Count; r++) {
                List<OcrTextBox> row = rows[r];
                row.Sort((a, b) => a.X.CompareTo(b.X));
                if (r > 0) sb.AppendLine();

                string prev = null;
                double prevRight = 0;
                double prevH = 16;
                for (int k = 0; k < row.Count; k++) {
                    OcrTextBox cur = row[k];
                    string w = cur.Text;
                    if (string.IsNullOrEmpty(w)) continue;
                    if (prev != null) {
                        char lastPrev = prev[prev.Length - 1];
                        char firstCur = w[0];
                        double gap = cur.X - prevRight;
                        double refH = Math.Max(prevH, cur.Height);
                        bool wideGap = prevRight > 0 && gap > refH * 0.9;
                        bool latinJoin = !IsCjkOrFullWidth(lastPrev) && !IsCjkOrFullWidth(firstCur);
                        if ((wideGap || latinJoin) &&
                            !char.IsWhiteSpace(lastPrev) && !char.IsWhiteSpace(firstCur)) {
                            sb.Append(' ');
                        }
                    }
                    sb.Append(w);
                    prev = w;
                    prevRight = cur.Right > cur.X ? cur.Right : cur.X;
                    prevH = cur.Height;
                }
            }
            return sb.ToString();
        }

        private static double GetRowAverageY(List<OcrTextBox> row) {
            double sum = 0;
            for (int i = 0; i < row.Count; i++) {
                sum += row[i].Y + row[i].Height * 0.5;
            }
            return row.Count == 0 ? 0 : sum / row.Count;
        }

        private static bool IsCjkOrFullWidth(char c) {
            return (c >= '\u4E00' && c <= '\u9FFF') ||
                   (c >= '\u3400' && c <= '\u4DBF') ||
                   (c >= '\u3000' && c <= '\u303F') ||
                   (c >= '\uFF00' && c <= '\uFFEF');
        }
    }
}
