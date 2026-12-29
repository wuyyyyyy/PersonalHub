using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PersonalHub.Modules.Screenshot {
    internal enum DrawTool {
        Select,
        Rect,
        Ellipse,
        Arrow,
        Brush,
        Text,
        Mosaic,
        Eraser
    }

    internal abstract class Annotation {
        public Color Color { get; set; }
        public int SizeLevel { get; set; } // 0=小, 1=中, 2=大

        protected Annotation(Color color, int sizeLevel) {
            Color = color;
            SizeLevel = sizeLevel;
        }

        public float GetStrokeWidth() {
            if (SizeLevel <= 0) return 2f;
            if (SizeLevel == 1) return 4f;
            return 6f;
        }

        public abstract void Draw(Graphics g, Point originOffset, MosaicSource mosaicSource);
        public abstract Annotation Clone();
    }

    internal sealed class RectAnnotation : Annotation {
        public Rectangle Bounds { get; set; }

        public RectAnnotation(Color color, int sizeLevel, Rectangle bounds)
            : base(color, sizeLevel) {
            Bounds = bounds;
        }

        public override void Draw(Graphics g, Point originOffset, MosaicSource mosaicSource) {
            if (Bounds.Width < 1 || Bounds.Height < 1) return;
            var r = new Rectangle(Bounds.X + originOffset.X, Bounds.Y + originOffset.Y, Bounds.Width, Bounds.Height);
            using (var pen = new Pen(Color, GetStrokeWidth())) {
                pen.LineJoin = LineJoin.Miter;
                g.DrawRectangle(pen, r);
            }
        }

        public bool HitTestBorder(Point pt, float radius) {
            float tol = radius + GetStrokeWidth() * 0.5f + 2f;
            float l = Bounds.Left, t = Bounds.Top, r = Bounds.Right, b = Bounds.Bottom;
            return AnnotationHelper.DistanceToSegment(pt, new PointF(l, t), new PointF(r, t)) <= tol ||
                   AnnotationHelper.DistanceToSegment(pt, new PointF(r, t), new PointF(r, b)) <= tol ||
                   AnnotationHelper.DistanceToSegment(pt, new PointF(r, b), new PointF(l, b)) <= tol ||
                   AnnotationHelper.DistanceToSegment(pt, new PointF(l, b), new PointF(l, t)) <= tol;
        }

        public override Annotation Clone() {
            return new RectAnnotation(Color, SizeLevel, Bounds);
        }
    }

    internal sealed class EllipseAnnotation : Annotation {
        public Rectangle Bounds { get; set; }

        public EllipseAnnotation(Color color, int sizeLevel, Rectangle bounds)
            : base(color, sizeLevel) {
            Bounds = bounds;
        }

        public override void Draw(Graphics g, Point originOffset, MosaicSource mosaicSource) {
            if (Bounds.Width < 1 || Bounds.Height < 1) return;
            var r = new Rectangle(Bounds.X + originOffset.X, Bounds.Y + originOffset.Y, Bounds.Width, Bounds.Height);
            using (var pen = new Pen(Color, GetStrokeWidth())) {
                g.DrawEllipse(pen, r);
            }
        }

        public bool HitTestBorder(Point pt, float radius) {
            if (Bounds.Width < 2 || Bounds.Height < 2) return false;
            float rx = Bounds.Width * 0.5f;
            float ry = Bounds.Height * 0.5f;
            float cx = Bounds.X + rx;
            float cy = Bounds.Y + ry;
            float dx = pt.X - cx;
            float dy = pt.Y - cy;
            float tol = radius + GetStrokeWidth() * 0.5f + 3f;

            float rxOut = rx + tol, ryOut = ry + tol;
            float rxIn = Math.Max(0.5f, rx - tol), ryIn = Math.Max(0.5f, ry - tol);
            float outVal = (dx * dx) / (rxOut * rxOut) + (dy * dy) / (ryOut * ryOut);
            if (outVal > 1.0f) return false;
            if (rx <= tol || ry <= tol) return true;
            float inVal = (dx * dx) / (rxIn * rxIn) + (dy * dy) / (ryIn * ryIn);
            return inVal >= 1.0f;
        }

        public override Annotation Clone() {
            return new EllipseAnnotation(Color, SizeLevel, Bounds);
        }
    }

    internal sealed class ArrowAnnotation : Annotation {
        public Point Start { get; set; }
        public Point End { get; set; }

        public ArrowAnnotation(Color color, int sizeLevel, Point start, Point end)
            : base(color, sizeLevel) {
            Start = start;
            End = end;
        }

        public override void Draw(Graphics g, Point originOffset, MosaicSource mosaicSource) {
            float sx = Start.X + originOffset.X;
            float sy = Start.Y + originOffset.Y;
            float ex = End.X + originOffset.X;
            float ey = End.Y + originOffset.Y;

            float dx = ex - sx;
            float dy = ey - sy;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 4f) return;

            float ux = dx / len;
            float uy = dy / len;
            float px = -uy;
            float py = ux;

            float w = GetStrokeWidth();
            float headLen = Math.Min(len * 0.65f, 12f + w * 2.8f);
            float headHalfW = 4.5f + w * 1.4f;
            float neckHalfW = Math.Max(1.2f, w * 0.65f);
            float tailHalfW = Math.Max(0.7f, w * 0.22f);

            float bx = ex - ux * headLen;
            float by = ey - uy * headLen;

            PointF[] pts = new PointF[] {
                new PointF(sx + px * tailHalfW, sy + py * tailHalfW),
                new PointF(bx + px * neckHalfW, by + py * neckHalfW),
                new PointF(bx + px * headHalfW, by + py * headHalfW),
                new PointF(ex, ey),
                new PointF(bx - px * headHalfW, by - py * headHalfW),
                new PointF(bx - px * neckHalfW, by - py * neckHalfW),
                new PointF(sx - px * tailHalfW, sy - py * tailHalfW)
            };

            using (var brush = new SolidBrush(Color)) {
                g.FillPolygon(brush, pts);
            }
        }

        public bool HitTest(Point pt, float radius) {
            float tol = radius + GetStrokeWidth() * 1.4f + 4f;
            return AnnotationHelper.DistanceToSegment(pt, Start, End) <= tol;
        }

        public override Annotation Clone() {
            return new ArrowAnnotation(Color, SizeLevel, Start, End);
        }
    }

    internal sealed class BrushAnnotation : Annotation {
        public List<PointF> Points { get; private set; }

        public BrushAnnotation(Color color, int sizeLevel, PointF firstPoint)
            : base(color, sizeLevel) {
            Points = new List<PointF> { firstPoint };
        }

        private BrushAnnotation(Color color, int sizeLevel, List<PointF> points)
            : base(color, sizeLevel) {
            Points = points;
        }

        public Rectangle AddPointAndGetDirtyRect(Point pt) {
            if (Points.Count == 0) {
                Points.Add(pt);
                int pad = (int)Math.Ceiling(GetStrokeWidth()) + 16;
                return new Rectangle(pt.X - pad, pt.Y - pad, pad * 2, pad * 2);
            }

            PointF last = Points[Points.Count - 1];
            float dx = pt.X - last.X;
            float dy = pt.Y - last.Y;
            // 过滤 1~2px 微小抖动，保留真实高速轨迹
            if (dx * dx + dy * dy < 3.5f) {
                return Rectangle.Empty;
            }

            PointF prev = Points.Count >= 2 ? Points[Points.Count - 2] : last;
            Points.Add(pt);

            float minX = Math.Min(prev.X, Math.Min(last.X, pt.X));
            float minY = Math.Min(prev.Y, Math.Min(last.Y, pt.Y));
            float maxX = Math.Max(prev.X, Math.Max(last.X, pt.X));
            float maxY = Math.Max(prev.Y, Math.Max(last.Y, pt.Y));
            int margin = (int)Math.Ceiling(GetStrokeWidth()) + 18;
            return new Rectangle(
                (int)Math.Floor(minX) - margin,
                (int)Math.Floor(minY) - margin,
                (int)Math.Ceiling(maxX - minX) + margin * 2,
                (int)Math.Ceiling(maxY - minY) + margin * 2
            );
        }

        public override void Draw(Graphics g, Point originOffset, MosaicSource mosaicSource) {
            int n = Points.Count;
            if (n == 0) return;

            float w = GetStrokeWidth();
            float ox = originOffset.X;
            float oy = originOffset.Y;

            if (n == 1) {
                using (var brush = new SolidBrush(Color)) {
                    g.FillEllipse(brush, Points[0].X + ox - w * 0.5f, Points[0].Y + oy - w * 0.5f, w, w);
                }
                return;
            }

            using (var pen = new Pen(Color, w)) {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (n == 2) {
                    g.DrawLine(pen, Points[0].X + ox, Points[0].Y + oy, Points[1].X + ox, Points[1].Y + oy);
                    return;
                }

                // 中点二次贝塞尔平滑（转为精确三次贝塞尔加入 GraphicsPath）：
                // 即便鼠标高速甩动采样间距较大，所有拐角仍保持 C1 连续圆滑，彻底消除折线棱角。
                using (var path = new GraphicsPath()) {
                    PointF p0 = new PointF(Points[0].X + ox, Points[0].Y + oy);
                    PointF p1 = new PointF(Points[1].X + ox, Points[1].Y + oy);
                    PointF prevMid = new PointF((p0.X + p1.X) * 0.5f, (p0.Y + p1.Y) * 0.5f);
                    path.AddLine(p0, prevMid);

                    for (int i = 1; i < n - 1; i++) {
                        PointF ctrl = new PointF(Points[i].X + ox, Points[i].Y + oy);
                        PointF next = new PointF(Points[i + 1].X + ox, Points[i + 1].Y + oy);
                        PointF mid = new PointF((ctrl.X + next.X) * 0.5f, (ctrl.Y + next.Y) * 0.5f);

                        // 二次贝塞尔 (prevMid, ctrl, mid) 精确等价于三次贝塞尔 (prevMid, c1, c2, mid)
                        PointF c1 = new PointF(prevMid.X + (2f / 3f) * (ctrl.X - prevMid.X), prevMid.Y + (2f / 3f) * (ctrl.Y - prevMid.Y));
                        PointF c2 = new PointF(mid.X + (2f / 3f) * (ctrl.X - mid.X), mid.Y + (2f / 3f) * (ctrl.Y - mid.Y));
                        path.AddBezier(prevMid, c1, c2, mid);
                        prevMid = mid;
                    }

                    PointF last = new PointF(Points[n - 1].X + ox, Points[n - 1].Y + oy);
                    path.AddLine(prevMid, last);
                    g.DrawPath(pen, path);
                }
            }
        }

        /// <summary>
        /// 按真实中点二次贝塞尔轨迹采样点列，供橡皮擦命中检测与局部切分使用，
        /// 确保擦除后剩余笔画保持与原平滑曲线完全一致的弧度而不会退化成折线。
        /// </summary>
        private List<PointF> SampleSmoothCurvePoints(float stepPx) {
            int n = Points.Count;
            var dense = new List<PointF>(n * 4);
            if (n == 0) return dense;
            if (n == 1) {
                dense.Add(Points[0]);
                return dense;
            }
            if (n == 2) {
                AppendLinearSampled(dense, Points[0], Points[1], stepPx, true);
                return dense;
            }

            PointF p0 = Points[0];
            PointF p1 = Points[1];
            PointF prevMid = new PointF((p0.X + p1.X) * 0.5f, (p0.Y + p1.Y) * 0.5f);
            AppendLinearSampled(dense, p0, prevMid, stepPx, true);

            for (int i = 1; i < n - 1; i++) {
                PointF ctrl = Points[i];
                PointF next = Points[i + 1];
                PointF mid = new PointF((ctrl.X + next.X) * 0.5f, (ctrl.Y + next.Y) * 0.5f);
                float chordLen = Dist(prevMid, ctrl) + Dist(ctrl, mid);
                int steps = Math.Max(2, (int)Math.Ceiling(chordLen / stepPx));
                for (int s = 1; s <= steps; s++) {
                    float t = (float)s / steps;
                    float omt = 1f - t;
                    float x = omt * omt * prevMid.X + 2f * omt * t * ctrl.X + t * t * mid.X;
                    float y = omt * omt * prevMid.Y + 2f * omt * t * ctrl.Y + t * t * mid.Y;
                    dense.Add(new PointF(x, y));
                }
                prevMid = mid;
            }

            AppendLinearSampled(dense, prevMid, Points[n - 1], stepPx, false);
            return dense;
        }

        private static void AppendLinearSampled(List<PointF> dst, PointF a, PointF b, float stepPx, bool includeStart) {
            if (includeStart) dst.Add(a);
            float len = Dist(a, b);
            int steps = Math.Max(1, (int)Math.Ceiling(len / stepPx));
            for (int s = 1; s <= steps; s++) {
                float t = (float)s / steps;
                dst.Add(new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t));
            }
        }

        private static float Dist(PointF a, PointF b) {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>
        /// 按橡皮擦圆形区域局部擦除画笔：沿真实贝塞尔平滑曲线采样后再切分，
        /// 擦除后剩余笔画完全保留原有顺滑弧度。
        /// </summary>
        public bool TryErasePartial(Point center, float radius, out List<BrushAnnotation> remaining) {
            remaining = null;
            if (Points.Count == 0) return false;

            float hitDist = radius + GetStrokeWidth() * 0.5f;
            float hitSq = hitDist * hitDist;

            // 先用包围盒快速排除远离橡皮擦的笔画
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < Points.Count; i++) {
                PointF p = Points[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
            if (center.X < minX - hitDist || center.X > maxX + hitDist ||
                center.Y < minY - hitDist || center.Y > maxY + hitDist) {
                return false;
            }

            List<PointF> dense = SampleSmoothCurvePoints(3.5f);
            bool hit = false;
            for (int i = 0; i < dense.Count; i++) {
                float dx = dense[i].X - center.X;
                float dy = dense[i].Y - center.Y;
                if (dx * dx + dy * dy <= hitSq) {
                    hit = true;
                    break;
                }
            }
            if (!hit) return false;

            remaining = new List<BrushAnnotation>();
            List<PointF> current = null;
            for (int i = 0; i < dense.Count; i++) {
                PointF pt = dense[i];
                float dx = pt.X - center.X;
                float dy = pt.Y - center.Y;
                bool inside = (dx * dx + dy * dy) <= hitSq;
                if (inside) {
                    if (current != null && current.Count >= 2) {
                        remaining.Add(new BrushAnnotation(Color, SizeLevel, current));
                    }
                    current = null;
                } else {
                    if (current == null) current = new List<PointF>();
                    current.Add(pt);
                }
            }
            if (current != null && current.Count >= 2) {
                remaining.Add(new BrushAnnotation(Color, SizeLevel, current));
            }
            return true;
        }

        public override Annotation Clone() {
            return new BrushAnnotation(Color, SizeLevel, new List<PointF>(Points));
        }
    }

    internal sealed class TextAnnotation : Annotation {
        public const float MinFontSize = 10f;
        public const float MaxFontSize = 120f;

        public Point Location { get; set; }
        public string Text { get; set; }
        public float FontSize { get; set; }

        public TextAnnotation(Color color, float fontSize, Point location, string text)
            : base(color, 1) {
            FontSize = ClampFontSize(fontSize);
            Location = location;
            Text = text ?? string.Empty;
        }

        public static float ClampFontSize(float size) {
            if (size < MinFontSize) return MinFontSize;
            if (size > MaxFontSize) return MaxFontSize;
            return size;
        }

        public Font CreateFont() {
            return new Font("Microsoft YaHei UI", ClampFontSize(FontSize), FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public Rectangle MeasureBounds(Graphics g, Point originOffset) {
            string sample = string.IsNullOrEmpty(Text) ? " " : Text;
            using (Font font = CreateFont()) {
                SizeF sz = g.MeasureString(sample, font, PointF.Empty, StringFormat.GenericTypographic);
                // 尾部换行时额外补一行高度，保证框选与光标区一致
                float lineH = font.GetHeight(g);
                float w = Math.Max(20f, sz.Width + 6f);
                float h = Math.Max(lineH, sz.Height);
                if (sample.EndsWith("\n")) {
                    h += lineH;
                }
                return new Rectangle(
                    Location.X + originOffset.X,
                    Location.Y + originOffset.Y,
                    (int)Math.Ceiling(w),
                    (int)Math.Ceiling(h)
                );
            }
        }

        public Rectangle MeasureBoundsFallback() {
            using (var bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp)) {
                return MeasureBounds(g, Point.Empty);
            }
        }

        public bool HitTest(Point pt, float extraMargin) {
            Rectangle r = MeasureBoundsFallback();
            int m = (int)Math.Ceiling(extraMargin);
            r.Inflate(m, m);
            return r.Contains(pt);
        }

        public override void Draw(Graphics g, Point originOffset, MosaicSource mosaicSource) {
            if (string.IsNullOrEmpty(Text)) return;
            using (Font font = CreateFont())
            using (var brush = new SolidBrush(Color)) {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawString(
                    Text,
                    font,
                    brush,
                    Location.X + originOffset.X,
                    Location.Y + originOffset.Y,
                    StringFormat.GenericTypographic
                );
            }
        }

        public override Annotation Clone() {
            return new TextAnnotation(Color, FontSize, Location, Text);
        }
    }

    internal sealed class MosaicSource : IDisposable {
        private readonly Bitmap _source;
        private readonly byte[] _pixels;
        private readonly int _stride;
        private readonly int _width;
        private readonly int _height;

        public int Width { get { return _width; } }
        public int Height { get { return _height; } }

        public MosaicSource(Bitmap source) {
            _source = source;
            _width = source.Width;
            _height = source.Height;

            var rect = new Rectangle(0, 0, _width, _height);
            BitmapData data = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try {
                _stride = Math.Abs(data.Stride);
                _pixels = new byte[_stride * _height];
                Marshal.Copy(data.Scan0, _pixels, 0, _pixels.Length);
            } finally {
                source.UnlockBits(data);
            }
        }

        public Color GetBlockColor(int x, int y, int blockSize) {
            int x0 = Math.Max(0, x);
            int y0 = Math.Max(0, y);
            int x1 = Math.Min(_width, x0 + blockSize);
            int y1 = Math.Min(_height, y0 + blockSize);
            if (x1 <= x0 || y1 <= y0) return Color.Black;

            long r = 0, g = 0, b = 0, count = 0;
            for (int py = y0; py < y1; py++) {
                int row = py * _stride;
                for (int px = x0; px < x1; px++) {
                    int idx = row + px * 4;
                    b += _pixels[idx];
                    g += _pixels[idx + 1];
                    r += _pixels[idx + 2];
                    count++;
                }
            }
            return Color.FromArgb(255, (int)(r / count), (int)(g / count), (int)(b / count));
        }

        public void Dispose() {
        }
    }

    internal sealed class MosaicAnnotation : Annotation {
        public int BlockSize { get; private set; }
        public int BrushRadiusCells { get; private set; }
        private readonly HashSet<long> _cells = new HashSet<long>();
        private readonly List<Point> _cellList = new List<Point>();

        public int CellCount {
            get { return _cellList.Count; }
        }

        public MosaicAnnotation(int sizeLevel)
            : base(Color.Transparent, sizeLevel) {
            if (sizeLevel <= 0) {
                BlockSize = 6;
                BrushRadiusCells = 1;
            } else if (sizeLevel == 1) {
                BlockSize = 10;
                BrushRadiusCells = 1;
            } else {
                BlockSize = 16;
                BrushRadiusCells = 1;
            }
        }

        private MosaicAnnotation(int sizeLevel, int blockSize, int radiusCells, List<Point> cells)
            : base(Color.Transparent, sizeLevel) {
            BlockSize = blockSize;
            BrushRadiusCells = radiusCells;
            for (int i = 0; i < cells.Count; i++) {
                Point p = cells[i];
                long key = ((long)p.X << 32) | (uint)p.Y;
                if (_cells.Add(key)) {
                    _cellList.Add(p);
                }
            }
        }

        public Rectangle StampAt(Point screenRelativePt, Rectangle selectionBounds) {
            int cx = screenRelativePt.X / BlockSize;
            int cy = screenRelativePt.Y / BlockSize;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;

            for (int dy = -BrushRadiusCells; dy <= BrushRadiusCells; dy++) {
                for (int dx = -BrushRadiusCells; dx <= BrushRadiusCells; dx++) {
                    if (dx * dx + dy * dy > BrushRadiusCells * BrushRadiusCells + 1) continue;
                    int gx = cx + dx;
                    int gy = cy + dy;
                    if (gx < 0 || gy < 0) continue;

                    var cellRect = new Rectangle(gx * BlockSize, gy * BlockSize, BlockSize, BlockSize);
                    if (!cellRect.IntersectsWith(selectionBounds)) continue;

                    long key = ((long)gx << 32) | (uint)gy;
                    if (_cells.Add(key)) {
                        _cellList.Add(new Point(gx, gy));
                        if (cellRect.Left < minX) minX = cellRect.Left;
                        if (cellRect.Top < minY) minY = cellRect.Top;
                        if (cellRect.Right > maxX) maxX = cellRect.Right;
                        if (cellRect.Bottom > maxY) maxY = cellRect.Bottom;
                    }
                }
            }

            if (minX == int.MaxValue) return Rectangle.Empty;
            return new Rectangle(minX - 2, minY - 2, (maxX - minX) + 4, (maxY - minY) + 4);
        }

        public bool EraseCellsInCircle(Point center, float radius) {
            if (_cellList.Count == 0) return false;
            float hitR = radius + BlockSize * 0.5f;
            float hitSq = hitR * hitR;
            bool changed = false;

            for (int i = _cellList.Count - 1; i >= 0; i--) {
                Point c = _cellList[i];
                float cx = c.X * BlockSize + BlockSize * 0.5f;
                float cy = c.Y * BlockSize + BlockSize * 0.5f;
                float dx = cx - center.X;
                float dy = cy - center.Y;
                if (dx * dx + dy * dy <= hitSq) {
                    _cellList.RemoveAt(i);
                    _cells.Remove(((long)c.X << 32) | (uint)c.Y);
                    changed = true;
                }
            }
            return changed;
        }

        public override void Draw(Graphics g, Point originOffset, MosaicSource mosaicSource) {
            if (mosaicSource == null || _cellList.Count == 0) return;
            SmoothingMode oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            try {
                using (var brush = new SolidBrush(Color.Black)) {
                    for (int i = 0; i < _cellList.Count; i++) {
                        Point cell = _cellList[i];
                        int sx = cell.X * BlockSize;
                        int sy = cell.Y * BlockSize;
                        if (sx >= mosaicSource.Width || sy >= mosaicSource.Height) continue;
                        int w = Math.Min(BlockSize, mosaicSource.Width - sx);
                        int h = Math.Min(BlockSize, mosaicSource.Height - sy);
                        brush.Color = mosaicSource.GetBlockColor(sx, sy, BlockSize);
                        g.FillRectangle(brush, sx + originOffset.X, sy + originOffset.Y, w, h);
                    }
                }
            } finally {
                g.SmoothingMode = oldMode;
            }
        }

        public override Annotation Clone() {
            return new MosaicAnnotation(SizeLevel, BlockSize, BrushRadiusCells, new List<Point>(_cellList));
        }
    }

    internal static class AnnotationHelper {
        public static Rectangle NormalizeRect(Point a, Point b) {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            int w = Math.Abs(a.X - b.X);
            int h = Math.Abs(a.Y - b.Y);
            return new Rectangle(x, y, w, h);
        }

        public static float DistanceToSegment(PointF p, PointF a, PointF b) {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float lenSq = dx * dx + dy * dy;
            if (lenSq < 0.0001f) {
                float ex = p.X - a.X;
                float ey = p.Y - a.Y;
                return (float)Math.Sqrt(ex * ex + ey * ey);
            }
            float t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
            if (t < 0f) t = 0f;
            else if (t > 1f) t = 1f;
            float projX = a.X + t * dx;
            float projY = a.Y + t * dy;
            float rx = p.X - projX;
            float ry = p.Y - projY;
            return (float)Math.Sqrt(rx * rx + ry * ry);
        }
    }
}
