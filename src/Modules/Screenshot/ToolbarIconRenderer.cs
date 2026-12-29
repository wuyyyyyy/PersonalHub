using System.Drawing;
using System.Drawing.Drawing2D;

namespace PersonalHub.Modules.Screenshot {
    internal enum ToolbarAction {
        Rect,
        Ellipse,
        Arrow,
        Brush,
        Text,
        Mosaic,
        Eraser,
        Undo,
        Scroll,
        DelayCapture,
        Record,
        Ocr,
        Save,
        Cancel,
        Done
    }

    /// <summary>
    /// 统一 16×16 光学网格纯矢量工具栏图标与圆角胶囊绘制器（1.6 px 圆头圆角统一线宽，零 ClearType 彩边）。
    /// </summary>
    internal static class ToolbarIconRenderer {
        public static void DrawIcon(Graphics g, ToolbarAction action, Rectangle rect, Color color) {
            GraphicsState state = g.Save();
            try {
                // Coordinates are local to the centered 16 px optical grid.
                g.TranslateTransform(rect.X + rect.Width / 2f - 8f, rect.Y + rect.Height / 2f - 8f);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                using (var pen = new Pen(color, 1.6f)) {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    DrawIconStrokes(g, action, pen);
                }
            } finally {
                g.Restore(state);
            }
        }

        private static void DrawIconStrokes(Graphics g, ToolbarAction action, Pen pen) {
            switch (action) {
                case ToolbarAction.Rect:
                    using (var frame = BuildRoundRectPath(new RectangleF(1.5f, 2.75f, 13f, 10.5f), 1.8f)) {
                        g.DrawPath(pen, frame);
                    }
                    break;
                case ToolbarAction.Ellipse:
                    g.DrawEllipse(pen, 1.25f, 2.75f, 13.5f, 10.5f);
                    break;
                case ToolbarAction.Arrow:
                    g.DrawLine(pen, 2.6f, 13.4f, 13.4f, 2.6f);
                    DrawJoinedLines(g, pen, 6.4f, 2.6f, 13.4f, 2.6f, 13.4f, 9.6f);
                    break;
                case ToolbarAction.Brush:
                    g.DrawPolygon(pen, new PointF[] {
                        new PointF(1.6f, 14.4f), new PointF(2.8f, 9.8f),
                        new PointF(11.3f, 1.3f), new PointF(14.7f, 4.7f),
                        new PointF(6.2f, 13.2f)
                    });
                    g.DrawLine(pen, 9.3f, 3.3f, 12.7f, 6.7f);
                    g.DrawLine(pen, 2.8f, 9.8f, 6.2f, 13.2f);
                    break;
                case ToolbarAction.Text:
                    DrawJoinedLines(g, pen, 2.3f, 14f, 8f, 1.8f, 13.7f, 14f);
                    g.DrawLine(pen, 4.4f, 9.5f, 11.6f, 9.5f);
                    break;
                case ToolbarAction.Mosaic:
                    using (var frame = BuildRoundRectPath(new RectangleF(1.75f, 1.75f, 12.5f, 12.5f), 1.8f))
                    using (var ink = new SolidBrush(pen.Color)) {
                        g.DrawPath(pen, frame);
                        for (int row = 0; row < 3; row++) {
                            for (int col = row % 2; col < 3; col += 2) {
                                g.FillRectangle(ink, 4f + col * 3f, 4f + row * 3f, 2f, 2f);
                            }
                        }
                    }
                    break;
                case ToolbarAction.Eraser:
                    using (var edge = new GraphicsPath()) {
                        edge.AddLine(2.1f, 9f, 8.9f, 2.2f);
                        edge.AddBezier(8.9f, 2.2f, 9.5f, 1.6f, 10.1f, 1.6f, 10.7f, 2.2f);
                        edge.AddLine(10.7f, 2.2f, 14f, 5.5f);
                        edge.AddBezier(14f, 5.5f, 14.6f, 6.1f, 14.6f, 6.7f, 14f, 7.3f);
                        edge.AddLine(14f, 7.3f, 7.6f, 13.7f);
                        edge.AddLine(7.6f, 13.7f, 5.1f, 13.7f);
                        edge.AddLine(5.1f, 13.7f, 2.1f, 10.7f);
                        edge.AddBezier(2.1f, 10.7f, 1.5f, 10.1f, 1.5f, 9.6f, 2.1f, 9f);
                        edge.CloseFigure();
                        g.DrawPath(pen, edge);
                    }
                    g.DrawLine(pen, 5.3f, 5.8f, 10.4f, 10.9f);
                    g.DrawLine(pen, 7.6f, 13.7f, 14.4f, 13.7f);
                    break;
                case ToolbarAction.Undo:
                    g.DrawBezier(pen, 13.3f, 12.8f, 15f, 6.5f, 10.4f, 2.7f, 2.1f, 6.5f);
                    DrawJoinedLines(g, pen, 4.1f, 1.8f, 2.1f, 6.5f, 6.8f, 8.5f);
                    break;
                case ToolbarAction.Scroll:
                    using (var page = BuildRoundRectPath(new RectangleF(2.5f, 1f, 11f, 14f), 1.8f)) {
                        g.DrawPath(pen, page);
                    }
                    g.DrawLine(pen, 8f, 4.3f, 8f, 11.6f);
                    DrawJoinedLines(g, pen, 5.5f, 9.1f, 8f, 11.6f, 10.5f, 9.1f);
                    break;
                case ToolbarAction.DelayCapture:
                    g.DrawLine(pen, 6f, 1.1f, 10f, 1.1f);
                    g.DrawLine(pen, 8f, 1.1f, 8f, 3.8f);
                    g.DrawEllipse(pen, 2.4f, 3.8f, 11.2f, 11.2f);
                    DrawJoinedLines(g, pen, 8f, 6.4f, 8f, 9.4f, 10.4f, 8.4f);
                    break;
                case ToolbarAction.Record:
                    g.DrawEllipse(pen, 1.4f, 1.4f, 13.2f, 13.2f);
                    using (var ink = new SolidBrush(pen.Color)) {
                        g.FillEllipse(ink, 5.2f, 5.2f, 5.6f, 5.6f);
                    }
                    break;
                case ToolbarAction.Ocr:
                    g.DrawLine(pen, 7.4f, 1.3f, 8.4f, 2.6f);
                    g.DrawLine(pen, 1.6f, 4.6f, 14.4f, 4.6f);
                    g.DrawBezier(pen, 11.5f, 4.8f, 10.9f, 8.6f, 6.6f, 12.4f, 1.9f, 14.2f);
                    g.DrawBezier(pen, 4.8f, 6.8f, 6.4f, 10.1f, 10.2f, 13f, 14.1f, 14.2f);
                    break;
                case ToolbarAction.Save:
                    g.DrawLine(pen, 8f, 1.4f, 8f, 10f);
                    DrawJoinedLines(g, pen, 4.7f, 6.7f, 8f, 10f, 11.3f, 6.7f);
                    using (var tray = new GraphicsPath()) {
                        tray.AddLine(1.6f, 10f, 1.6f, 12.4f);
                        tray.AddArc(1.6f, 10.6f, 3.6f, 3.6f, 180f, -90f);
                        tray.AddArc(10.8f, 10.6f, 3.6f, 3.6f, 90f, -90f);
                        tray.AddLine(14.4f, 12.4f, 14.4f, 10f);
                        g.DrawPath(pen, tray);
                    }
                    break;
                case ToolbarAction.Cancel:
                    g.DrawLine(pen, 2.75f, 2.75f, 13.25f, 13.25f);
                    g.DrawLine(pen, 13.25f, 2.75f, 2.75f, 13.25f);
                    break;
                case ToolbarAction.Done:
                    DrawJoinedLines(g, pen, 1.6f, 8f, 5.8f, 12.2f, 14.4f, 3.3f);
                    break;
            }
        }

        private static void DrawJoinedLines(Graphics g, Pen pen, float x1, float y1, float x2, float y2, float x3, float y3) {
            g.DrawLines(pen, new PointF[] { new PointF(x1, y1), new PointF(x2, y2), new PointF(x3, y3) });
        }

        public static void FillRoundRect(Graphics g, Brush brush, Rectangle r, int radius) {
            using (GraphicsPath path = BuildRoundRectPath(r, radius)) {
                g.FillPath(brush, path);
            }
        }

        public static void DrawRoundRect(Graphics g, Pen pen, Rectangle r, int radius) {
            using (GraphicsPath path = BuildRoundRectPath(r, radius)) {
                g.DrawPath(pen, path);
            }
        }

        public static GraphicsPath BuildRoundRectPath(RectangleF r, float radius) {
            var path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}