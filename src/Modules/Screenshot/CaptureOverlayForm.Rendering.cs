using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PersonalHub.Modules.Screenshot {
    internal sealed partial class CaptureOverlayForm {
        protected override void OnPaint(PaintEventArgs e) {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            // 1. 绘制冻结底图
            g.DrawImageUnscaled(_screenBitmap, 0, 0);

            Rectangle activeRect = (_mode == Mode.Picking && !_isSelectingDrag) ? _hoverRect : _selection;

            // 2. 暗色遮罩（挖空选区）
            using (var dimBrush = new SolidBrush(Color.FromArgb(115, 0, 0, 0))) {
                if (activeRect.Width > 0 && activeRect.Height > 0) {
                    DrawDimOutside(g, dimBrush, activeRect);
                } else {
                    g.FillRectangle(dimBrush, ClientRectangle);
                }
            }

            // 2.5 若开启“捕捉鼠标指针”，在底图之上、遮罩与标注之下渲染已捕获的光标
            if (_showCapturedCursor && _capturedCursor != null && activeRect.Width > 0 && activeRect.Height > 0) {
                GraphicsState cursorState = g.Save();
                g.SetClip(activeRect);
                _capturedCursor.DrawOnto(g, Point.Empty);
                g.Restore(cursorState);
            }

            // 3. 在选区内渲染所有已提交标注、正在绘制的标注、选中/编辑中透明文本框与橡皮擦光标
            if (_mode == Mode.Selected && _selection.Width > 0 && _selection.Height > 0) {
                GraphicsState state = g.Save();
                g.SetClip(_selection);
                g.PixelOffsetMode = PixelOffsetMode.Default;
                g.SmoothingMode = SmoothingMode.AntiAlias;

                for (int i = 0; i < _annotations.Count; i++) {
                    // 正在重新编辑某条已有文本时，跳过旧对象改由 _editingText 实时透明渲染
                    if (_editingExistingTarget != null && ReferenceEquals(_annotations[i], _editingExistingTarget)) {
                        continue;
                    }
                    _annotations[i].Draw(g, Point.Empty, _mosaicSource);
                }

                if (_activeAnnotation != null) {
                    _activeAnnotation.Draw(g, Point.Empty, _mosaicSource);
                }

                if (_selectedText != null && _editingText == null) {
                    DrawSelectedTextFrame(g, _selectedText);
                }

                if (_editingText != null) {
                    DrawEditingTextTransparent(g, _editingText);
                }

                if (_activeTool == DrawTool.Eraser && _selection.Contains(_mousePos) &&
                    !_toolbarRect.Contains(_mousePos) && !_subbarRect.Contains(_mousePos)) {
                    DrawEraserCursor(g, _mousePos, GetEraserRadius(_sizeLevel));
                }

                g.Restore(state);
            }

            // 4. 选区边框 + 8 个圆形控点 + 尺寸徽章
            if (activeRect.Width > 0 && activeRect.Height > 0) {
                g.SmoothingMode = SmoothingMode.None;
                using (var pen = new Pen(AccentBlue, _mode == Mode.Picking && !_isSelectingDrag ? 2f : 1.5f)) {
                    g.DrawRectangle(pen, activeRect.X, activeRect.Y, Math.Max(0, activeRect.Width - 1), Math.Max(0, activeRect.Height - 1));
                }
                g.SmoothingMode = SmoothingMode.AntiAlias;

                if (_mode == Mode.Selected || _isSelectingDrag) {
                    DrawHandles(g, activeRect);
                }
                DrawSizeBadge(g, activeRect);
            }

            // 5. 工具栏与属性子栏（仅 Selected 且非正在拖拽时显示）
            bool showBars = (_mode == Mode.Selected && !_isMovingSelection && _resizeHandle == HandlePos.None && _activeAnnotation == null && !_isErasing);
            if (showBars) {
                LayoutToolbar();
                DrawToolbar(g);
                if (ShouldShowSubbar()) {
                    DrawSubbar(g);
                }
            } else {
                _toolbarRect = Rectangle.Empty;
                _subbarRect = Rectangle.Empty;
                _toolbarButtons.Clear();
            }

            // 6. 角边放大镜（Picking 模式、框选拖拽中、调整控点中显示）
            bool showLoupe = (_mode == Mode.Picking) || _resizeHandle != HandlePos.None;
            if (showLoupe) {
                DrawMagnifierLoupe(g);
            }
        }

        private void DrawSelectedTextFrame(Graphics g, TextAnnotation textAnn) {
            Rectangle r = textAnn.MeasureBounds(g, Point.Empty);
            r.Inflate(5, 3);
            g.SmoothingMode = SmoothingMode.None;
            using (var pen = new Pen(AccentBlue, 1.2f)) {
                pen.DashStyle = DashStyle.Dash;
                g.DrawRectangle(pen, r);
            }
            using (var fill = new SolidBrush(Color.White))
            using (var pen = new Pen(AccentBlue, 1f)) {
                Point[] corners = new[] {
                    new Point(r.Left, r.Top),
                    new Point(r.Right, r.Top),
                    new Point(r.Right, r.Bottom),
                    new Point(r.Left, r.Bottom)
                };
                for (int i = 0; i < corners.Length; i++) {
                    g.FillRectangle(fill, corners[i].X - 2, corners[i].Y - 2, 5, 5);
                    g.DrawRectangle(pen, corners[i].X - 2, corners[i].Y - 2, 5, 5);
                }
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
        }

        private void DrawEditingTextTransparent(Graphics g, TextAnnotation editing) {
            Rectangle bounds = editing.MeasureBounds(g, Point.Empty);
            if (bounds.Width < 48) bounds.Width = 48;
            Rectangle frame = Rectangle.Inflate(bounds, 6, 4);

            // 完全透明背景：只画细虚线边框 + 真实字体文字 + 闪烁输入光标，彻底去除白底遮挡
            g.SmoothingMode = SmoothingMode.None;
            using (var darkOutline = new Pen(Color.FromArgb(140, 0, 0, 0), 1f))
            using (var blueDash = new Pen(Color.FromArgb(220, 56, 158, 255), 1.2f)) {
                blueDash.DashStyle = DashStyle.Dash;
                g.DrawRectangle(darkOutline, frame.X - 1, frame.Y - 1, frame.Width + 2, frame.Height + 2);
                g.DrawRectangle(blueDash, frame);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // 全选 (Ctrl+A) 时给出柔和蓝色半透明高亮反馈
            if (_imeProxyBox.SelectionLength > 0 && _imeProxyBox.SelectionLength >= (editing.Text != null ? editing.Text.Length : 0)) {
                using (var selBg = new SolidBrush(Color.FromArgb(95, 59, 130, 246))) {
                    g.FillRectangle(selBg, bounds);
                }
            }

            editing.Draw(g, Point.Empty, _mosaicSource);

            PointF caretPos;
            float lineH;
            ComputeCaretPosition(g, editing, _imeProxyBox.SelectionStart, out caretPos, out lineH);
            if (_caretVisible) {
                using (var caretPen = new Pen(editing.Color, 1.5f)) {
                    g.DrawLine(caretPen, caretPos.X, caretPos.Y + 1f, caretPos.X, caretPos.Y + Math.Max(12f, lineH - 2f));
                }
            }
        }

        private static void ComputeCaretPosition(Graphics g, TextAnnotation ann, int charIndex, out PointF caretPos, out float lineHeight) {
            string full = ann.Text ?? string.Empty;
            if (charIndex < 0) charIndex = 0;
            if (charIndex > full.Length) charIndex = full.Length;

            using (Font font = ann.CreateFont()) {
                lineHeight = font.GetHeight(g);
                string before = full.Substring(0, charIndex).Replace("\r", string.Empty);
                string[] lines = before.Split('\n');
                int lineIdx = lines.Length - 1;
                string curLine = lines[lineIdx];

                float xOff = 0f;
                if (curLine.Length > 0) {
                    // GenericTypographic 会忽略尾部空格宽度，补一个哨兵字符再减哨兵宽度保证末尾空格光标准确
                    SizeF withSentinel = g.MeasureString(curLine + "|", font, PointF.Empty, StringFormat.GenericTypographic);
                    SizeF sentinelOnly = g.MeasureString("|", font, PointF.Empty, StringFormat.GenericTypographic);
                    xOff = Math.Max(0f, withSentinel.Width - sentinelOnly.Width);
                }
                caretPos = new PointF(ann.Location.X + xOff, ann.Location.Y + lineIdx * lineHeight);
            }
        }

        private static void DrawEraserCursor(Graphics g, Point center, float radius) {
            using (var outer = new Pen(Color.FromArgb(180, 0, 0, 0), 2f))
            using (var inner = new Pen(Color.FromArgb(235, 255, 255, 255), 1.2f)) {
                g.DrawEllipse(outer, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
                g.DrawEllipse(inner, center.X - radius, center.Y - radius, radius * 2f, radius * 2f);
            }
        }

        private void DrawDimOutside(Graphics g, Brush dimBrush, Rectangle hole) {
            int cw = ClientSize.Width;
            int ch = ClientSize.Height;
            int left = Math.Max(0, hole.Left);
            int top = Math.Max(0, hole.Top);
            int right = Math.Min(cw, hole.Right);
            int bottom = Math.Min(ch, hole.Bottom);

            if (top > 0) g.FillRectangle(dimBrush, 0, 0, cw, top);
            if (bottom < ch) g.FillRectangle(dimBrush, 0, bottom, cw, ch - bottom);
            if (left > 0 && bottom > top) g.FillRectangle(dimBrush, 0, top, left, bottom - top);
            if (right < cw && bottom > top) g.FillRectangle(dimBrush, right, top, cw - right, bottom - top);
        }

        private void DrawHandles(Graphics g, Rectangle r) {
            Point[] pts = GetHandleCenters(r);
            using (var fill = new SolidBrush(Color.White))
            using (var pen = new Pen(AccentBlue, 1.5f)) {
                for (int i = 0; i < pts.Length; i++) {
                    g.FillEllipse(fill, pts[i].X - HandleRadius, pts[i].Y - HandleRadius, HandleRadius * 2, HandleRadius * 2);
                    g.DrawEllipse(pen, pts[i].X - HandleRadius, pts[i].Y - HandleRadius, HandleRadius * 2, HandleRadius * 2);
                }
            }
        }

        private static Point[] GetHandleCenters(Rectangle r) {
            int mx = r.Left + r.Width / 2;
            int my = r.Top + r.Height / 2;
            return new Point[] {
                new Point(r.Left, r.Top),
                new Point(mx, r.Top),
                new Point(r.Right, r.Top),
                new Point(r.Right, my),
                new Point(r.Right, r.Bottom),
                new Point(mx, r.Bottom),
                new Point(r.Left, r.Bottom),
                new Point(r.Left, my)
            };
        }

        private void DrawSizeBadge(Graphics g, Rectangle r) {
            string text = string.Format("{0} × {1}  px", r.Width, r.Height);
            using (var font = new Font("Consolas", 9f, FontStyle.Regular)) {
                SizeF sz = g.MeasureString(text, font);
                int w = (int)Math.Ceiling(sz.Width) + 12;
                int h = (int)Math.Ceiling(sz.Height) + 6;
                int x = r.Left;
                int y = r.Top - h - 6;
                if (y < 4) y = r.Top + 6;
                if (x + w > ClientSize.Width - 4) x = ClientSize.Width - w - 4;
                if (x < 4) x = 4;

                var box = new Rectangle(x, y, w, h);
                using (var bg = new SolidBrush(PanelDark))
                using (var border = new Pen(PanelBorder, 1f))
                using (var fg = new SolidBrush(Color.White)) {
                    g.FillRectangle(bg, box);
                    g.DrawRectangle(border, box);
                    g.DrawString(text, font, fg, x + 6, y + 3);
                }
            }
        }

        private void DrawMagnifierLoupe(Graphics g) {
            int totalH = LoupeHeight + LoupeInfoHeight;
            int offset = 18;
            int x = _mousePos.X + offset;
            int y = _mousePos.Y + offset;

            if (x + LoupeWidth > ClientSize.Width - 6) x = _mousePos.X - LoupeWidth - offset;
            if (y + totalH > ClientSize.Height - 6) y = _mousePos.Y - totalH - offset;
            if (x < 6) x = 6;
            if (y < 6) y = 6;

            var loupeRect = new Rectangle(x, y, LoupeWidth, LoupeHeight);
            var infoRect = new Rectangle(x, y + LoupeHeight, LoupeWidth, LoupeInfoHeight);

            const int srcW = 33;
            const int srcH = 25;
            int sx = _mousePos.X - srcW / 2;
            int sy = _mousePos.Y - srcH / 2;

            using (var bg = new SolidBrush(Color.Black)) {
                g.FillRectangle(bg, loupeRect);
            }

            int validLeft = Math.Max(0, sx);
            int validTop = Math.Max(0, sy);
            int validRight = Math.Min(_screenBitmap.Width, sx + srcW);
            int validBottom = Math.Min(_screenBitmap.Height, sy + srcH);
            if (validRight > validLeft && validBottom > validTop) {
                float scaleX = (float)LoupeWidth / srcW;
                float scaleY = (float)LoupeHeight / srcH;
                var srcRect = new Rectangle(validLeft, validTop, validRight - validLeft, validBottom - validTop);
                var dstRect = new RectangleF(
                    x + (validLeft - sx) * scaleX,
                    y + (validTop - sy) * scaleY,
                    srcRect.Width * scaleX,
                    srcRect.Height * scaleY
                );
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_screenBitmap, dstRect, srcRect, GraphicsUnit.Pixel);
            }

            int cx = x + (srcW / 2) * 4;
            int cy = y + (srcH / 2) * 4;
            using (var crossBrush = new SolidBrush(Color.FromArgb(120, 30, 136, 229))) {
                g.FillRectangle(crossBrush, x, cy, LoupeWidth, 4);
                g.FillRectangle(crossBrush, cx, y, 4, LoupeHeight);
            }
            g.SmoothingMode = SmoothingMode.None;
            using (var whitePen = new Pen(Color.White, 1f))
            using (var blackPen = new Pen(Color.Black, 1f)) {
                g.DrawRectangle(whitePen, cx - 1, cy - 1, 6, 6);
                g.DrawRectangle(blackPen, cx, cy, 4, 4);
            }

            Point screenPt = ToScreenPoint(_mousePos);
            Color pxColor = SamplePixel(_mousePos);
            string colorText = _showRgb
                ? string.Format("{0},{1},{2}", pxColor.R, pxColor.G, pxColor.B)
                : string.Format("#{0:X2}{1:X2}{2:X2}", pxColor.R, pxColor.G, pxColor.B);
            if (!string.IsNullOrEmpty(_colorCopiedNote) && DateTime.Now <= _colorCopiedUntil) {
                colorText = _colorCopiedNote;
            }

            using (var bg = new SolidBrush(PanelDark))
            using (var border = new Pen(PanelBorder, 1f))
            using (var fg = new SolidBrush(Color.White))
            using (var subFg = new SolidBrush(Color.FromArgb(209, 213, 219)))
            using (var font = new Font("Microsoft YaHei UI", 8.25f))
            using (var mono = new Font("Consolas", 8.5f)) {
                g.FillRectangle(bg, infoRect);
                g.DrawRectangle(border, x, y, LoupeWidth, totalH);
                g.DrawLine(border, x, y + LoupeHeight, x + LoupeWidth, y + LoupeHeight);

                string coord = string.Format("({0} , {1})", screenPt.X, screenPt.Y);
                SizeF coordSz = g.MeasureString(coord, mono);
                g.DrawString(coord, mono, fg, x + (LoupeWidth - coordSz.Width) / 2f, infoRect.Y + 6);

                int swSize = 11;
                SizeF colSz = g.MeasureString(colorText, mono);
                float rowW = swSize + 6 + colSz.Width;
                float rowX = x + (LoupeWidth - rowW) / 2f;
                float rowY = infoRect.Y + 25;
                using (var swBrush = new SolidBrush(pxColor)) {
                    g.FillRectangle(swBrush, rowX, rowY + 1, swSize, swSize);
                    g.DrawRectangle(Pens.White, rowX, rowY + 1, swSize, swSize);
                }
                g.DrawString(colorText, mono, fg, rowX + swSize + 6, rowY);

                string copyColorKey = FormatHotkeyHint(ScreenshotModule.CopyColorHotkeyId, "C");
                string toggleModeKey = FormatHotkeyHint(ScreenshotModule.ToggleColorModeHotkeyId, "Shift");
                string hint1 = string.Format("按 {0} 复制颜色值", copyColorKey);
                string hint2 = string.Format("按 {0} 切换 RGB/HEX", toggleModeKey);
                SizeF h1 = g.MeasureString(hint1, font);
                SizeF h2 = g.MeasureString(hint2, font);
                g.DrawString(hint1, font, subFg, x + (LoupeWidth - h1.Width) / 2f, infoRect.Y + 43);
                g.DrawString(hint2, font, subFg, x + (LoupeWidth - h2.Width) / 2f, infoRect.Y + 59);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
        }

        private void LayoutToolbar() {
            _toolbarButtons.Clear();
            ToolbarAction[] actions;
            string[] tips;
            int[] sepAfter;

            if (_recordPickerMode) {
                actions = new[] { ToolbarAction.Record, ToolbarAction.Cancel };
                tips = new[] {
                    string.Format("开始录屏 ({0})", FormatHotkeyHint(ScreenshotModule.CopyHotkeyId, "Enter")),
                    string.Format("取消 ({0})", FormatHotkeyHint(ScreenshotModule.CancelHotkeyId, "Esc"))
                };
                sepAfter = new int[0];
            } else {
                actions = new[] {
                    ToolbarAction.Rect, ToolbarAction.Ellipse, ToolbarAction.Arrow,
                    ToolbarAction.Brush, ToolbarAction.Text, ToolbarAction.Mosaic, ToolbarAction.Eraser,
                    ToolbarAction.Undo,
                    ToolbarAction.Scroll, ToolbarAction.DelayCapture, ToolbarAction.Record, ToolbarAction.Ocr, ToolbarAction.Save,
                    ToolbarAction.Cancel, ToolbarAction.Done
                };
                tips = new[] {
                    "矩形", "椭圆", "箭头",
                    "画笔", "文字", "马赛克", "橡皮擦",
                    string.Format("撤销 ({0})", FormatHotkeyHint(ScreenshotModule.UndoHotkeyId, "Ctrl+Z")),
                    "长截图", "延时截图（选定区域）", "录制 MP4（选定区域）", "文字识别",
                    string.Format("保存 ({0})", FormatHotkeyHint(ScreenshotModule.SaveHotkeyId, "Ctrl+S")),
                    string.Format("取消 ({0})", FormatHotkeyHint(ScreenshotModule.CancelHotkeyId, "Esc")),
                    string.Format("复制完成 ({0})", FormatHotkeyHint(ScreenshotModule.CopyHotkeyId, "Enter"))
                };
                sepAfter = new[] { 6, 7, 12 };
            }

            int sepGap = 9;
            int btnGap = 2;
            int totalW = ToolbarPadX * 2;
            for (int i = 0; i < actions.Length; i++) {
                totalW += ToolbarBtnSize;
                if (i < actions.Length - 1) {
                    totalW += Array.IndexOf(sepAfter, i) >= 0 ? sepGap : btnGap;
                }
            }
            int totalH = ToolbarBtnSize + ToolbarPadY * 2;

            bool needSubbar = ShouldShowSubbar();
            int extraH = needSubbar ? (SubbarHeight + 4) : 0;

            int x = _selection.Right - totalW;
            if (x < 6) x = 6;
            if (x + totalW > ClientSize.Width - 6) x = ClientSize.Width - totalW - 6;

            int y = _selection.Bottom + 8;
            if (y + totalH + extraH > ClientSize.Height - 6) {
                y = _selection.Top - totalH - 8;
                if (y - extraH < 6) {
                    y = Math.Max(6, _selection.Bottom - totalH - 8);
                }
            }

            _toolbarRect = new Rectangle(x, y, totalW, totalH);
            int cx = x + ToolbarPadX;
            int cy = y + ToolbarPadY;
            for (int i = 0; i < actions.Length; i++) {
                _toolbarButtons.Add(new ToolbarButtonRect {
                    Action = actions[i],
                    Rect = new Rectangle(cx, cy, ToolbarBtnSize, ToolbarBtnSize),
                    Tip = tips[i]
                });
                cx += ToolbarBtnSize + (Array.IndexOf(sepAfter, i) >= 0 ? sepGap : btnGap);
            }

            _sizeDotRects.Clear();
            _colorSwatchRects.Clear();
            if (needSubbar) {
                bool isTextSub = ShouldShowFontSizeControl();
                bool showColors = isTextSub || (_activeTool != DrawTool.Mosaic && _activeTool != DrawTool.Eraser);
                int leftPartW = isTextSub ? 66 : (3 * 24);
                int subW = 14 + leftPartW + (showColors ? (12 + PaletteColors.Length * 22) : 0);
                int subX = _toolbarRect.Left;
                if (subX + subW > ClientSize.Width - 6) subX = ClientSize.Width - subW - 6;
                int subY = _toolbarRect.Bottom + 4;
                if (subY + SubbarHeight > ClientSize.Height - 6) {
                    subY = _toolbarRect.Top - SubbarHeight - 4;
                }
                _subbarRect = new Rectangle(subX, subY, subW, SubbarHeight);

                int sx = subX + 8;
                if (!isTextSub) {
                    int sy = subY + (SubbarHeight - 20) / 2;
                    for (int i = 0; i < 3; i++) {
                        _sizeDotRects.Add(new Rectangle(sx, sy, 20, 20));
                        sx += 24;
                    }
                } else {
                    sx += 66;
                }

                if (showColors) {
                    sx += 10;
                    for (int i = 0; i < PaletteColors.Length; i++) {
                        _colorSwatchRects.Add(new Rectangle(sx, subY + (SubbarHeight - 16) / 2, 16, 16));
                        sx += 22;
                    }
                }
            } else {
                _subbarRect = Rectangle.Empty;
            }
        }

        private void SyncFontSizeComboPlacement() {
            bool show = ShouldShowFontSizeControl() && !_subbarRect.IsEmpty;
            if (show) {
                Point targetLoc = new Point(_subbarRect.Left + 8, _subbarRect.Top + (_subbarRect.Height - _fontSizeCombo.Height) / 2);
                if (_fontSizeCombo.Location != targetLoc) {
                    _fontSizeCombo.Location = targetLoc;
                }
                if (!_fontSizeCombo.Visible) {
                    _fontSizeCombo.Visible = true;
                }
            } else if (_fontSizeCombo.Visible) {
                _fontSizeCombo.Visible = false;
            }
        }

        private void DrawToolbar(Graphics g) {
            using (var bg = new SolidBrush(PanelDark))
            using (var border = new Pen(PanelBorder, 1f)) {
                ToolbarIconRenderer.FillRoundRect(g, bg, _toolbarRect, 6);
                ToolbarIconRenderer.DrawRoundRect(g, border, _toolbarRect, 6);
            }

            if (!_recordPickerMode && _toolbarButtons.Count > 12) {
                using (var sep = new Pen(Color.FromArgb(75, 120, 130, 145), 1f)) {
                    int[] afterIdx = new[] { 6, 7, 12 };
                    for (int i = 0; i < afterIdx.Length; i++) {
                        Rectangle br = _toolbarButtons[afterIdx[i]].Rect;
                        int sx = br.Right + 4;
                        g.DrawLine(sep, sx, _toolbarRect.Top + 9, sx, _toolbarRect.Bottom - 9);
                    }
                }
            }

            for (int i = 0; i < _toolbarButtons.Count; i++) {
                ToolbarButtonRect btn = _toolbarButtons[i];
                bool isActive = IsActionActive(btn.Action);
                bool isHover = _hoverAction.HasValue && _hoverAction.Value == btn.Action;
                bool isEnabled = btn.Action != ToolbarAction.Undo || _undoStack.Count > 0;

                if (isActive || isHover) {
                    Color hi = isActive ? Color.FromArgb(180, 30, 136, 229) : Color.FromArgb(90, 255, 255, 255);
                    using (var hb = new SolidBrush(hi)) {
                        ToolbarIconRenderer.FillRoundRect(g, hb, Rectangle.Inflate(btn.Rect, -1, -1), 4);
                    }
                }

                Color iconColor = !isEnabled
                    ? Color.FromArgb(110, 120, 130)
                    : (btn.Action == ToolbarAction.Done
                        ? AccentGreen
                        : (btn.Action == ToolbarAction.Record
                            ? Color.FromArgb(239, 68, 68)
                            : (btn.Action == ToolbarAction.Cancel ? Color.FromArgb(248, 113, 113) : (isActive ? Color.White : Color.FromArgb(234, 236, 239)))));
                ToolbarIconRenderer.DrawIcon(g, btn.Action, btn.Rect, iconColor);
            }
        }

        private void DrawSubbar(Graphics g) {
            using (var bg = new SolidBrush(PanelDark))
            using (var border = new Pen(PanelBorder, 1f)) {
                ToolbarIconRenderer.FillRoundRect(g, bg, _subbarRect, 5);
                ToolbarIconRenderer.DrawRoundRect(g, border, _subbarRect, 5);
            }

            int[] dotD = new[] { 5, 9, 13 };
            for (int i = 0; i < _sizeDotRects.Count; i++) {
                Rectangle r = _sizeDotRects[i];
                bool selected = (_sizeLevel == i);
                if (selected) {
                    using (var hi = new SolidBrush(Color.FromArgb(150, 30, 136, 229))) {
                        ToolbarIconRenderer.FillRoundRect(g, hi, r, 4);
                    }
                }
                int d = dotD[i];
                using (var dot = new SolidBrush(selected ? Color.White : Color.FromArgb(209, 213, 219))) {
                    g.FillEllipse(dot, r.X + (r.Width - d) / 2f, r.Y + (r.Height - d) / 2f, d, d);
                }
            }

            if (_colorSwatchRects.Count > 0) {
                int sepX = ShouldShowFontSizeControl()
                    ? (_subbarRect.Left + 74)
                    : (_sizeDotRects[2].Right + 6);
                using (var sep = new Pen(Color.FromArgb(75, 120, 130, 145), 1f)) {
                    g.DrawLine(sep, sepX, _subbarRect.Top + 7, sepX, _subbarRect.Bottom - 7);
                }

                Color currentColor = _editingText != null
                    ? _editingText.Color
                    : (_selectedText != null ? _selectedText.Color : _activeColor);

                for (int i = 0; i < _colorSwatchRects.Count; i++) {
                    Rectangle r = _colorSwatchRects[i];
                    Color c = PaletteColors[i];
                    using (var b = new SolidBrush(c)) {
                        g.FillRectangle(b, r);
                    }
                    bool selected = c.ToArgb() == currentColor.ToArgb();
                    using (var p = new Pen(selected ? AccentBlue : Color.FromArgb(160, 255, 255, 255), selected ? 2f : 1f)) {
                        g.DrawRectangle(p, r);
                    }
                }
            }
        }
    }
}