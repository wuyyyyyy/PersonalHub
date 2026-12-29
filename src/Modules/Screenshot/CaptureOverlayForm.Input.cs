using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace PersonalHub.Modules.Screenshot {
    internal sealed partial class CaptureOverlayForm {
        private static HandlePos HitTestHandle(Rectangle r, Point pt) {
            HandlePos[] order = new[] {
                HandlePos.TopLeft, HandlePos.Top, HandlePos.TopRight, HandlePos.Right,
                HandlePos.BottomRight, HandlePos.Bottom, HandlePos.BottomLeft, HandlePos.Left
            };
            Point[] centers = GetHandleCenters(r);
            for (int i = 0; i < centers.Length; i++) {
                int dx = pt.X - centers[i].X;
                int dy = pt.Y - centers[i].Y;
                if (dx * dx + dy * dy <= HandleHitRadius * HandleHitRadius) {
                    return order[i];
                }
            }
            return HandlePos.None;
        }

        private TextAnnotation HitTestCommittedText(Point pt) {
            for (int i = _annotations.Count - 1; i >= 0; i--) {
                var txt = _annotations[i] as TextAnnotation;
                if (txt != null && txt.HitTest(pt, 5f)) {
                    return txt;
                }
            }
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            _mousePos = e.Location;

            if (e.Button == MouseButtons.Right) {
                if (_editingText != null) {
                    CancelTextEdit();
                    return;
                }
                if (_mode == Mode.Selected) {
                    ResetToPicking();
                } else {
                    Close();
                }
                return;
            }

            if (e.Button == MouseButtons.Middle) {
                if (_mode == Mode.Selected && _selection.Width > 0 && _selection.Height > 0) {
                    if (_recordPickerMode) {
                        StartRegionRecording();
                    } else {
                        if (_editingText != null) CommitTextEdit();
                        CompleteAndCopy();
                    }
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            if (_mode == Mode.Selected) {
                if (TryHandleToolbarClick(e.Location)) return;
                if (TryHandleSubbarClick(e.Location)) return;
            }

            if (_editingText != null) {
                // 如果点击在正在编辑的文本框内，允许拖动其边框或保持输入焦点；点击框外则提交
                Rectangle editRect = _editingText.MeasureBoundsFallback();
                if (editRect.Width < 48) editRect.Width = 48;
                Rectangle padded = Rectangle.Inflate(editRect, 8, 6);
                if (padded.Contains(e.Location)) {
                    _isDraggingText = true;
                    _textDragPushedUndo = true; // 编辑态已保留回滚副本
                    _textDragStartCursor = e.Location;
                    _textDragStartLocation = _editingText.Location;
                    Capture = true;
                    _imeProxyBox.Focus();
                    return;
                }
                CommitTextEdit();
            }

            if (_mode == Mode.Picking) {
                _isSelectingDrag = true;
                _dragStart = e.Location;
                _selection = Rectangle.Empty;
                Capture = true;
                Invalidate();
                return;
            }

            // 选中态与文字工具下，优先命中已有文字标注（单击选中/拖动移动，双击进入修改）
            if (!_recordPickerMode && (_activeTool == DrawTool.Select || _activeTool == DrawTool.Text)) {
                TextAnnotation hitText = HitTestCommittedText(e.Location);
                if (hitText != null) {
                    _selectedText = hitText;
                    _activeColor = hitText.Color;
                    _textFontSize = hitText.FontSize;
                    SyncFontSizeCombo(hitText.FontSize);

                    _isDraggingText = true;
                    _textDragPushedUndo = false;
                    _textDragStartCursor = e.Location;
                    _textDragStartLocation = hitText.Location;
                    Capture = true;
                    Focus();
                    SyncOverlayControls();
                    Invalidate();
                    return;
                }
            }

            if (_selectedText != null) {
                _selectedText = null;
                SyncOverlayControls();
                Invalidate();
            }

            if (_activeTool == DrawTool.Select) {
                HandlePos handle = HitTestHandle(_selection, e.Location);
                if (handle != HandlePos.None) {
                    _resizeHandle = handle;
                    _resizeAnchorRect = _selection;
                    Capture = true;
                    SyncOverlayControls();
                    Invalidate();
                    return;
                }
                if (_selection.Contains(e.Location)) {
                    _isMovingSelection = true;
                    _moveStartCursor = e.Location;
                    _moveStartSelection = _selection;
                    Capture = true;
                    SyncOverlayControls();
                    Invalidate();
                    return;
                }
            } else if (_activeTool == DrawTool.Eraser) {
                if (_selection.Contains(e.Location)) {
                    _isErasing = true;
                    _eraserPushedUndo = false;
                    _lastEraserPos = e.Location;
                    Capture = true;
                    SyncOverlayControls();
                    ApplyEraserAt(e.Location);
                    Invalidate();
                }
            } else if (_selection.Contains(e.Location)) {
                StartAnnotation(e.Location);
                SyncOverlayControls();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            Point prevMouse = _mousePos;
            _mousePos = e.Location;

            if (_mode == Mode.Picking) {
                if (_isSelectingDrag) {
                    _selection = AnnotationHelper.NormalizeRect(_dragStart, e.Location);
                } else {
                    _hoverRect = ToClientRect(WindowDetector.HitTest(_windowRects, ToScreenPoint(e.Location), _virtualScreen));
                }
                Cursor = Cursors.Cross;
                Invalidate();
                return;
            }

            if (_isDraggingText) {
                TextAnnotation target = _editingText ?? _selectedText;
                if (target != null) {
                    int dx = e.Location.X - _textDragStartCursor.X;
                    int dy = e.Location.Y - _textDragStartCursor.Y;
                    if (Math.Abs(dx) > 1 || Math.Abs(dy) > 1) {
                        if (!_textDragPushedUndo && _editingText == null) {
                            PushUndoSnapshot();
                            _textDragPushedUndo = true;
                        }
                        int nx = Math.Max(_selection.Left, Math.Min(_selection.Right - 16, _textDragStartLocation.X + dx));
                        int ny = Math.Max(_selection.Top, Math.Min(_selection.Bottom - 16, _textDragStartLocation.Y + dy));
                        target.Location = new Point(nx, ny);
                        Invalidate();
                    }
                }
                return;
            }

            if (_isMovingSelection) {
                int dx = e.Location.X - _moveStartCursor.X;
                int dy = e.Location.Y - _moveStartCursor.Y;
                int nx = Math.Max(0, Math.Min(ClientSize.Width - _moveStartSelection.Width, _moveStartSelection.X + dx));
                int ny = Math.Max(0, Math.Min(ClientSize.Height - _moveStartSelection.Height, _moveStartSelection.Y + dy));
                _selection = new Rectangle(nx, ny, _moveStartSelection.Width, _moveStartSelection.Height);
                Invalidate();
                return;
            }

            if (_resizeHandle != HandlePos.None) {
                _selection = ComputeResizedRect(_resizeAnchorRect, _resizeHandle, e.Location);
                Invalidate();
                return;
            }

            if (_isErasing) {
                ApplyEraserSegment(_lastEraserPos, e.Location);
                _lastEraserPos = e.Location;
                Invalidate();
                return;
            }

            if (_activeAnnotation != null) {
                Rectangle dirty = UpdateAnnotationAndGetDirtyRect(e.Location);
                if (!dirty.IsEmpty) {
                    // 画笔与马赛克局部脏矩形重绘：避免每帧全屏 1080p 重画导致 WM_MOUSEMOVE 合并掉点
                    dirty.Intersect(_selection);
                    if (!dirty.IsEmpty) {
                        Invalidate(dirty);
                    }
                } else if (!(_activeAnnotation is BrushAnnotation) && !(_activeAnnotation is MosaicAnnotation)) {
                    Invalidate();
                }
                return;
            }

            bool wasEraser = (_activeTool == DrawTool.Eraser);
            UpdateHoverState(e.Location);
            if (wasEraser) {
                int r = (int)Math.Ceiling(GetEraserRadius(_sizeLevel)) + 6;
                Invalidate(new Rectangle(prevMouse.X - r, prevMouse.Y - r, r * 2, r * 2));
                Invalidate(new Rectangle(e.Location.X - r, e.Location.Y - r, r * 2, r * 2));
            } else {
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Middle) {
                if (_mode == Mode.Selected && _selection.Width > 0 && _selection.Height > 0) {
                    if (_recordPickerMode) {
                        StartRegionRecording();
                    } else {
                        if (_editingText != null) CommitTextEdit();
                        CompleteAndCopy();
                    }
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            if (_isDraggingText) {
                _isDraggingText = false;
                Capture = false;
                if (_editingText != null) {
                    _imeProxyBox.Focus();
                }
                Invalidate();
                return;
            }

            if (_isSelectingDrag) {
                _isSelectingDrag = false;
                Capture = false;
                Rectangle custom = AnnotationHelper.NormalizeRect(_dragStart, e.Location);
                if (custom.Width >= 5 && custom.Height >= 5) {
                    _selection = custom;
                } else if (_hoverRect.Width >= 5 && _hoverRect.Height >= 5) {
                    _selection = _hoverRect;
                } else {
                    return;
                }
                _mode = Mode.Selected;
                _activeTool = DrawTool.Select;
                SyncOverlayControls();
                Invalidate();
                return;
            }

            if (_isMovingSelection) {
                _isMovingSelection = false;
                Capture = false;
                SyncOverlayControls();
                Invalidate();
                return;
            }

            if (_resizeHandle != HandlePos.None) {
                _resizeHandle = HandlePos.None;
                Capture = false;
                SyncOverlayControls();
                Invalidate();
                return;
            }

            if (_isErasing) {
                _isErasing = false;
                Capture = false;
                SyncOverlayControls();
                Invalidate();
                return;
            }

            if (_activeAnnotation != null) {
                FinishAnnotation();
                Capture = false;
                SyncOverlayControls();
                Invalidate();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e) {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || _mode != Mode.Selected) return;
            if (_toolbarRect.Contains(e.Location) || _subbarRect.Contains(e.Location)) return;

            // 双击任意已有文字标注：直接进入透明在线修改模式
            if (!_recordPickerMode && (_activeTool == DrawTool.Select || _activeTool == DrawTool.Text)) {
                TextAnnotation hitText = HitTestCommittedText(e.Location);
                if (hitText != null) {
                    BeginEditExistingText(hitText);
                    return;
                }
            }

            if (_activeTool == DrawTool.Select && _selection.Contains(e.Location)) {
                if (_recordPickerMode) {
                    StartRegionRecording();
                } else {
                    // 按个人习惯：左键双击选区空白处贴到屏幕并退出截屏
                    PinCapture();
                }
            }
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);

            // 字号输入框或透明文字输入期间不拦截普通字符快捷键
            if (_fontSizeCombo.Focused) {
                return;
            }
            if (_editingText != null) {
                return;
            }

            if (_selectedText != null && (e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back)) {
                PushUndoSnapshot();
                _annotations.Remove(_selectedText);
                _selectedText = null;
                Invalidate();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (MatchesHotkey(ScreenshotModule.CancelHotkeyId, e, Keys.Escape, false, false, false)) {
                if (_selectedText != null) {
                    _selectedText = null;
                    Invalidate();
                } else {
                    Close();
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (MatchesHotkey(ScreenshotModule.ToggleColorModeHotkeyId, e, Keys.ShiftKey, false, false, false)) {
                _showRgb = !_showRgb;
                Invalidate();
                e.Handled = true;
                return;
            }

            if (MatchesHotkey(ScreenshotModule.ToggleCursorHotkeyId, e, Keys.A, false, false, false)) {
                if (_capturedCursor != null) {
                    _showCapturedCursor = !_showCapturedCursor;
                    Invalidate();
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (MatchesHotkey(ScreenshotModule.UndoHotkeyId, e, Keys.Z, true, false, false)) {
                UndoLast();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (MatchesHotkey(ScreenshotModule.SaveHotkeyId, e, Keys.S, true, false, false) && _mode == Mode.Selected) {
                SaveCapture();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (MatchesHotkey(ScreenshotModule.CopyColorHotkeyId, e, Keys.C, false, false, false) &&
                (_mode == Mode.Picking || _resizeHandle != HandlePos.None)) {
                CopyColorUnderCursor();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (MatchesHotkey(ScreenshotModule.CopyHotkeyId, e, Keys.Return, false, false, false) && _mode == Mode.Selected) {
                if (_recordPickerMode) {
                    StartRegionRecording();
                } else {
                    CompleteAndCopy();
                }
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (_mode == Mode.Selected && e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.C &&
                (_hotkeys == null || !_hotkeys.HasAnyLocalBindingInScope(ScreenshotModule.ScreenshotScope, e))) {
                CompleteAndCopy();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            if (_mode == Mode.Selected && _activeTool == DrawTool.Select &&
                (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)) {
                int step = e.Shift ? 10 : 1;
                int dx = e.KeyCode == Keys.Left ? -step : (e.KeyCode == Keys.Right ? step : 0);
                int dy = e.KeyCode == Keys.Up ? -step : (e.KeyCode == Keys.Down ? step : 0);
                if (_selectedText != null) {
                    PushUndoSnapshot();
                    int nx = Math.Max(_selection.Left, Math.Min(_selection.Right - 16, _selectedText.Location.X + dx));
                    int ny = Math.Max(_selection.Top, Math.Min(_selection.Bottom - 16, _selectedText.Location.Y + dy));
                    _selectedText.Location = new Point(nx, ny);
                } else {
                    int nx = Math.Max(0, Math.Min(ClientSize.Width - _selection.Width, _selection.X + dx));
                    int ny = Math.Max(0, Math.Min(ClientSize.Height - _selection.Height, _selection.Y + dy));
                    _selection = new Rectangle(nx, ny, _selection.Width, _selection.Height);
                }
                Invalidate();
                e.Handled = true;
            }
        }

        private void CopyColorUnderCursor() {
            Color c = SamplePixel(_mousePos);
            string val = _showRgb
                ? string.Format("RGB({0}, {1}, {2})", c.R, c.G, c.B)
                : string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
            try {
                Clipboard.SetText(val);
                _colorCopiedNote = "已复制 " + val;
                _colorCopiedUntil = DateTime.Now.AddMilliseconds(900);
                Invalidate();
            } catch {
            }
        }

        private bool TryHandleToolbarClick(Point pt) {
            if (!_toolbarRect.Contains(pt)) return false;
            for (int i = 0; i < _toolbarButtons.Count; i++) {
                if (_toolbarButtons[i].Rect.Contains(pt)) {
                    ExecuteToolbarAction(_toolbarButtons[i].Action);
                    return true;
                }
            }
            return true;
        }

        private bool TryHandleSubbarClick(Point pt) {
            if (!_subbarRect.Contains(pt)) return false;
            for (int i = 0; i < _sizeDotRects.Count; i++) {
                if (_sizeDotRects[i].Contains(pt)) {
                    _sizeLevel = i;
                    Invalidate();
                    return true;
                }
            }
            for (int i = 0; i < _colorSwatchRects.Count; i++) {
                if (_colorSwatchRects[i].Contains(pt)) {
                    _activeColor = PaletteColors[i];
                    if (_editingText != null) {
                        _editingText.Color = _activeColor;
                        _imeProxyBox.Focus();
                    } else if (_selectedText != null && _selectedText.Color.ToArgb() != _activeColor.ToArgb()) {
                        PushUndoSnapshot();
                        _selectedText.Color = _activeColor;
                    }
                    Invalidate();
                    return true;
                }
            }
            return true;
        }

        private void ExecuteToolbarAction(ToolbarAction action) {
            if (_editingText != null) {
                CommitTextEdit();
            }

            switch (action) {
                case ToolbarAction.Rect: ToggleTool(DrawTool.Rect); break;
                case ToolbarAction.Ellipse: ToggleTool(DrawTool.Ellipse); break;
                case ToolbarAction.Arrow: ToggleTool(DrawTool.Arrow); break;
                case ToolbarAction.Brush: ToggleTool(DrawTool.Brush); break;
                case ToolbarAction.Text: ToggleTool(DrawTool.Text); break;
                case ToolbarAction.Mosaic: ToggleTool(DrawTool.Mosaic); break;
                case ToolbarAction.Eraser: ToggleTool(DrawTool.Eraser); break;
                case ToolbarAction.Undo: UndoLast(); break;
                case ToolbarAction.Scroll: StartScrollCapture(); break;
                case ToolbarAction.DelayCapture: StartRegionDelayCapture(); break;
                case ToolbarAction.Record: StartRegionRecording(); break;
                case ToolbarAction.Ocr: RunOcr(); break;
                case ToolbarAction.Save: SaveCapture(); break;
                case ToolbarAction.Cancel: Close(); break;
                case ToolbarAction.Done: CompleteAndCopy(); break;
            }
        }

        private void ToggleTool(DrawTool tool) {
            _activeTool = (_activeTool == tool) ? DrawTool.Select : tool;
            if (_activeTool != DrawTool.Select && _activeTool != DrawTool.Text) {
                _selectedText = null;
            }
            if (_activeTool == DrawTool.Text) {
                SyncFontSizeCombo(_textFontSize);
            }
            SyncOverlayControls();
            Invalidate();
        }

        private void StartAnnotation(Point pt) {
            switch (_activeTool) {
                case DrawTool.Rect:
                    _dragStart = pt;
                    _activeAnnotation = new RectAnnotation(_activeColor, _sizeLevel, new Rectangle(pt.X, pt.Y, 0, 0));
                    Capture = true;
                    break;
                case DrawTool.Ellipse:
                    _dragStart = pt;
                    _activeAnnotation = new EllipseAnnotation(_activeColor, _sizeLevel, new Rectangle(pt.X, pt.Y, 0, 0));
                    Capture = true;
                    break;
                case DrawTool.Arrow:
                    _dragStart = pt;
                    _activeAnnotation = new ArrowAnnotation(_activeColor, _sizeLevel, pt, pt);
                    Capture = true;
                    break;
                case DrawTool.Brush:
                    _activeAnnotation = new BrushAnnotation(_activeColor, _sizeLevel, pt);
                    Capture = true;
                    break;
                case DrawTool.Mosaic:
                    var mosaic = new MosaicAnnotation(_sizeLevel);
                    mosaic.StampAt(pt, _selection);
                    _activeAnnotation = mosaic;
                    Capture = true;
                    break;
                case DrawTool.Text:
                    BeginNewText(pt);
                    break;
            }
        }

        private Rectangle UpdateAnnotationAndGetDirtyRect(Point pt) {
            if (_activeAnnotation is RectAnnotation) {
                ((RectAnnotation)_activeAnnotation).Bounds = AnnotationHelper.NormalizeRect(_dragStart, pt);
            } else if (_activeAnnotation is EllipseAnnotation) {
                ((EllipseAnnotation)_activeAnnotation).Bounds = AnnotationHelper.NormalizeRect(_dragStart, pt);
            } else if (_activeAnnotation is ArrowAnnotation) {
                ((ArrowAnnotation)_activeAnnotation).End = pt;
            } else if (_activeAnnotation is BrushAnnotation) {
                return ((BrushAnnotation)_activeAnnotation).AddPointAndGetDirtyRect(pt);
            } else if (_activeAnnotation is MosaicAnnotation) {
                return ((MosaicAnnotation)_activeAnnotation).StampAt(pt, _selection);
            }
            return Rectangle.Empty;
        }

        private void FinishAnnotation() {
            Annotation finished = _activeAnnotation;
            _activeAnnotation = null;
            if (finished == null) return;

            var rectAnn = finished as RectAnnotation;
            if (rectAnn != null && (rectAnn.Bounds.Width < 3 || rectAnn.Bounds.Height < 3)) return;

            var ellAnn = finished as EllipseAnnotation;
            if (ellAnn != null && (ellAnn.Bounds.Width < 3 || ellAnn.Bounds.Height < 3)) return;

            var arrAnn = finished as ArrowAnnotation;
            if (arrAnn != null) {
                int dx = arrAnn.End.X - arrAnn.Start.X;
                int dy = arrAnn.End.Y - arrAnn.Start.Y;
                if (dx * dx + dy * dy < 16) return;
            }

            PushUndoSnapshot();
            _annotations.Add(finished);
        }

        private void ApplyEraserSegment(Point from, Point to) {
            float radius = GetEraserRadius(_sizeLevel);
            float dx = to.X - from.X;
            float dy = to.Y - from.Y;
            float dist = (float)Math.Sqrt(dx * dx + dy * dy);
            float step = Math.Max(4f, radius * 0.45f);
            int count = Math.Max(1, (int)Math.Ceiling(dist / step));
            for (int i = 1; i <= count; i++) {
                float t = (float)i / count;
                ApplyEraserAt(new Point((int)Math.Round(from.X + dx * t), (int)Math.Round(from.Y + dy * t)));
            }
        }

        private void ApplyEraserAt(Point center) {
            float radius = GetEraserRadius(_sizeLevel);
            bool anyChange = false;
            var nextList = new List<Annotation>(_annotations.Count);

            for (int i = 0; i < _annotations.Count; i++) {
                Annotation ann = _annotations[i];
                var brush = ann as BrushAnnotation;
                if (brush != null) {
                    List<BrushAnnotation> pieces;
                    if (brush.TryErasePartial(center, radius, out pieces)) {
                        if (!_eraserPushedUndo) {
                            PushUndoSnapshot();
                            _eraserPushedUndo = true;
                        }
                        anyChange = true;
                        for (int p = 0; p < pieces.Count; p++) nextList.Add(pieces[p]);
                    } else {
                        nextList.Add(ann);
                    }
                    continue;
                }

                var mosaic = ann as MosaicAnnotation;
                if (mosaic != null) {
                    // 先克隆再探测避免未 pushUndo 前直接原地修改
                    var probe = (MosaicAnnotation)mosaic.Clone();
                    if (probe.EraseCellsInCircle(center, radius)) {
                        if (!_eraserPushedUndo) {
                            PushUndoSnapshot();
                            _eraserPushedUndo = true;
                        }
                        anyChange = true;
                        if (probe.CellCount > 0) nextList.Add(probe);
                    } else {
                        nextList.Add(ann);
                    }
                    continue;
                }

                bool hit = false;
                var rect = ann as RectAnnotation;
                if (rect != null) hit = rect.HitTestBorder(center, radius);
                var ell = ann as EllipseAnnotation;
                if (ell != null) hit = ell.HitTestBorder(center, radius);
                var arr = ann as ArrowAnnotation;
                if (arr != null) hit = arr.HitTest(center, radius);
                var txt = ann as TextAnnotation;
                if (txt != null) hit = txt.HitTest(center, radius * 0.6f);

                if (hit) {
                    if (!_eraserPushedUndo) {
                        PushUndoSnapshot();
                        _eraserPushedUndo = true;
                    }
                    anyChange = true;
                    if (ReferenceEquals(ann, _selectedText)) _selectedText = null;
                } else {
                    nextList.Add(ann);
                }
            }

            if (anyChange) {
                _annotations.Clear();
                _annotations.AddRange(nextList);
            }
        }

        private void UndoLast() {
            if (_editingText != null) {
                CancelTextEdit();
                return;
            }
            if (_undoStack.Count == 0) return;

            List<Annotation> prev = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _annotations.Clear();
            _annotations.AddRange(prev);
            _selectedText = null;
            SyncOverlayControls();
            Invalidate();
        }

        private void UpdateHoverState(Point pt) {
            ToolbarAction? nextHover = null;
            string tip = null;

            if (_toolbarRect.Contains(pt)) {
                for (int i = 0; i < _toolbarButtons.Count; i++) {
                    if (_toolbarButtons[i].Rect.Contains(pt)) {
                        nextHover = _toolbarButtons[i].Action;
                        tip = _toolbarButtons[i].Tip;
                        break;
                    }
                }
                Cursor = Cursors.Hand;
            } else if (_subbarRect.Contains(pt)) {
                Cursor = Cursors.Hand;
            } else if (!_recordPickerMode && (_activeTool == DrawTool.Select || _activeTool == DrawTool.Text) && HitTestCommittedText(pt) != null) {
                Cursor = Cursors.SizeAll;
            } else if (_activeTool == DrawTool.Select) {
                HandlePos hp = HitTestHandle(_selection, pt);
                if (hp != HandlePos.None) {
                    Cursor = GetHandleCursor(hp);
                } else if (_selection.Contains(pt)) {
                    Cursor = Cursors.SizeAll;
                } else {
                    Cursor = Cursors.Default;
                }
            } else if (_activeTool == DrawTool.Text && _selection.Contains(pt)) {
                Cursor = Cursors.IBeam;
            } else if (_activeTool == DrawTool.Eraser && _selection.Contains(pt)) {
                Cursor = Cursors.Cross;
            } else if (_selection.Contains(pt)) {
                Cursor = Cursors.Cross;
            } else {
                Cursor = Cursors.Default;
            }

            _hoverAction = nextHover;
            if (tip != _lastTip) {
                _lastTip = tip;
                if (string.IsNullOrEmpty(tip)) {
                    _toolTip.Hide(this);
                } else {
                    _toolTip.SetToolTip(this, tip);
                }
            }
        }

        private static Cursor GetHandleCursor(HandlePos hp) {
            switch (hp) {
                case HandlePos.TopLeft:
                case HandlePos.BottomRight:
                    return Cursors.SizeNWSE;
                case HandlePos.TopRight:
                case HandlePos.BottomLeft:
                    return Cursors.SizeNESW;
                case HandlePos.Top:
                case HandlePos.Bottom:
                    return Cursors.SizeNS;
                case HandlePos.Left:
                case HandlePos.Right:
                    return Cursors.SizeWE;
                default:
                    return Cursors.Default;
            }
        }

        private Rectangle ComputeResizedRect(Rectangle anchor, HandlePos handle, Point pt) {
            int l = anchor.Left;
            int t = anchor.Top;
            int r = anchor.Right;
            int b = anchor.Bottom;

            if (handle == HandlePos.TopLeft || handle == HandlePos.Left || handle == HandlePos.BottomLeft) l = pt.X;
            if (handle == HandlePos.TopRight || handle == HandlePos.Right || handle == HandlePos.BottomRight) r = pt.X;
            if (handle == HandlePos.TopLeft || handle == HandlePos.Top || handle == HandlePos.TopRight) t = pt.Y;
            if (handle == HandlePos.BottomLeft || handle == HandlePos.Bottom || handle == HandlePos.BottomRight) b = pt.Y;

            Rectangle norm = AnnotationHelper.NormalizeRect(new Point(l, t), new Point(r, b));
            norm.Intersect(ClientRectangle);
            if (norm.Width < 5) norm.Width = 5;
            if (norm.Height < 5) norm.Height = 5;
            return norm;
        }
    }
}