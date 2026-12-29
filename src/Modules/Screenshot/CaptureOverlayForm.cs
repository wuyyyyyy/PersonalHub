using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using PersonalHub.Core.Hotkeys;
using PersonalHub.Core.Platform;

namespace PersonalHub.Modules.Screenshot {
    internal sealed partial class CaptureOverlayForm : Form {
        private enum Mode {
            Picking,
            Selected
        }

        private enum HandlePos {
            None,
            TopLeft,
            Top,
            TopRight,
            Right,
            BottomRight,
            Bottom,
            BottomLeft,
            Left
        }


        private struct ToolbarButtonRect {
            public ToolbarAction Action;
            public Rectangle Rect;
            public string Tip;
        }

        private static readonly Color AccentBlue = Color.FromArgb(30, 136, 229);     // #1E88E5
        private static readonly Color AccentGreen = Color.FromArgb(34, 197, 94);     // #22C55E
        private static readonly Color PanelDark = Color.FromArgb(242, 26, 26, 30);
        private static readonly Color PanelBorder = Color.FromArgb(160, 72, 72, 82);
        private static readonly Color[] PaletteColors = new[] {
            Color.FromArgb(239, 68, 68),   // 红
            Color.FromArgb(245, 158, 11),  // 橙黄
            Color.FromArgb(34, 197, 94),   // 绿
            Color.FromArgb(59, 130, 246),  // 蓝
            Color.FromArgb(255, 255, 255), // 白
            Color.FromArgb(17, 24, 39)     // 黑
        };
        private static readonly int[] FontSizePresets = new[] { 12, 14, 16, 18, 20, 24, 28, 36, 48, 64 };

        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int HandleRadius = 4;
        private const int HandleHitRadius = 7;
        private const int LoupeWidth = 132;
        private const int LoupeHeight = 100;
        private const int LoupeInfoHeight = 78;
        private const int ToolbarBtnSize = 30;
        private const int ToolbarPadX = 6;
        private const int ToolbarPadY = 5;
        private const int SubbarHeight = 32;
        private const int MaxUndoSteps = 50;

        private readonly Rectangle _virtualScreen;
        private readonly Bitmap _screenBitmap;
        private readonly MosaicSource _mosaicSource;
        private readonly List<Rectangle> _windowRects;
        private readonly CapturedCursor _capturedCursor;
        private readonly HotkeyManager _hotkeys;
        private readonly Action<Bitmap, Point> _onPin;
        private readonly Action<Bitmap> _onOcr;
        private readonly Action<Rectangle> _onScroll;
        private readonly Action<Rectangle> _onDelayCapture;
        private readonly Action<Rectangle> _onStartRecord;
        private readonly bool _recordPickerMode;

        private bool _showCapturedCursor;

        private Mode _mode = Mode.Picking;
        private Rectangle _hoverRect;
        private Rectangle _selection;
        private Point _mousePos;
        private bool _showRgb;
        private string _colorCopiedNote;
        private DateTime _colorCopiedUntil;

        private bool _isSelectingDrag;
        private Point _dragStart;
        private bool _isMovingSelection;
        private Point _moveStartCursor;
        private Rectangle _moveStartSelection;
        private HandlePos _resizeHandle = HandlePos.None;
        private Rectangle _resizeAnchorRect;

        private DrawTool _activeTool = DrawTool.Select;
        private Color _activeColor = Color.FromArgb(239, 68, 68);
        private int _sizeLevel = 1; // 0=小, 1=中, 2=大
        private float _textFontSize = 20f;
        private readonly List<Annotation> _annotations = new List<Annotation>();
        private readonly List<List<Annotation>> _undoStack = new List<List<Annotation>>();
        private Annotation _activeAnnotation;

        // 橡皮擦拖拽状态
        private bool _isErasing;
        private bool _eraserPushedUndo;
        private Point _lastEraserPos;

        // 可选中 / 拖动 / 重新编辑的透明文字标注状态
        private TextAnnotation _selectedText;
        private bool _isDraggingText;
        private bool _textDragPushedUndo;
        private Point _textDragStartCursor;
        private Point _textDragStartLocation;

        // 透明实时编辑中的文字 + 1x1 隐藏 IME 代理输入框（无白色底框，原生支持中文输入法候选框）
        private TextAnnotation _editingText;
        private TextAnnotation _editingExistingTarget; // 非 null 表示正在重新编辑已有文本
        private TextAnnotation _editingOriginalBackup;
        private readonly Panel _imeProxyHost;
        private readonly TextBox _imeProxyBox;
        private readonly System.Windows.Forms.Timer _caretBlinkTimer;
        private bool _caretVisible = true;
        private bool _syncingImeText;

        // 子工具栏字号下拉/输入框（仅在文字工具或选中/编辑文本时显示）
        private readonly ComboBox _fontSizeCombo;
        private bool _updatingFontCombo;

        private Rectangle _toolbarRect;
        private Rectangle _subbarRect;
        private readonly List<ToolbarButtonRect> _toolbarButtons = new List<ToolbarButtonRect>();
        private readonly List<Rectangle> _sizeDotRects = new List<Rectangle>();
        private readonly List<Rectangle> _colorSwatchRects = new List<Rectangle>();
        private ToolbarAction? _hoverAction;
        private readonly ToolTip _toolTip;
        private string _lastTip;

        protected override CreateParams CreateParams {
            get {
                CreateParams cp = base.CreateParams;
                cp.ExStyle = (cp.ExStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
                return cp;
            }
        }

        public CaptureOverlayForm(
            Rectangle virtualScreen,
            Bitmap screenBitmap,
            List<Rectangle> windowRects,
            CapturedCursor capturedCursor,
            bool initialShowCursor,
            HotkeyManager hotkeyManager,
            Icon windowIcon,
            Action<Bitmap, Point> onPin,
            Action<Bitmap> onOcr,
            Action<Rectangle> onScroll,
            Action<Rectangle> onDelayCapture,
            Action<Rectangle> onStartRecord,
            Rectangle? initialSelectionScreenRect,
            bool recordPickerMode
        ) {
            _virtualScreen = virtualScreen;
            _screenBitmap = screenBitmap;
            _mosaicSource = new MosaicSource(screenBitmap);
            _windowRects = windowRects ?? new List<Rectangle>();
            _capturedCursor = capturedCursor;
            _showCapturedCursor = initialShowCursor;
            _hotkeys = hotkeyManager;
            _onPin = onPin;
            _onOcr = onOcr;
            _onScroll = onScroll;
            _onDelayCapture = onDelayCapture;
            _onStartRecord = onStartRecord;
            _recordPickerMode = recordPickerMode;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = virtualScreen;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer,
                true
            );
            Cursor = Cursors.Cross;
            if (windowIcon != null) {
                Icon = windowIcon;
            }

            _toolTip = new ToolTip {
                InitialDelay = 280,
                ReshowDelay = 120,
                AutoPopDelay = 3000
            };

            // 1x1 隐藏 IME 代理：放在光标正下方且底色取自底层像素（肉眼零可见白框），同时让中文输入法候选框精准贴在光标下方
            _imeProxyBox = new TextBox {
                Multiline = true,
                AcceptsReturn = true,
                WordWrap = false,
                BorderStyle = BorderStyle.None,
                Location = Point.Empty,
                Size = new Size(160, 40),
                TabStop = false
            };
            _imeProxyBox.TextChanged += OnImeProxyTextChanged;
            _imeProxyBox.KeyDown += OnImeProxyKeyDown;
            _imeProxyBox.KeyUp += (s, e) => { _caretVisible = true; UpdateImeProxyLocation(); Invalidate(); };

            _imeProxyHost = new Panel {
                Location = new Point(-50, -50),
                Size = new Size(1, 1),
                Visible = false,
                TabStop = false
            };
            _imeProxyHost.Controls.Add(_imeProxyBox);
            Controls.Add(_imeProxyHost);

            _caretBlinkTimer = new System.Windows.Forms.Timer();
            _caretBlinkTimer.Interval = 520;
            _caretBlinkTimer.Tick += (s, e) => {
                if (_editingText != null) {
                    _caretVisible = !_caretVisible;
                    Invalidate();
                }
            };

            // 子栏字号可输入下拉框（支持下拉选预设，也支持直接输入任意字号）
            _fontSizeCombo = new ComboBox {
                DropDownStyle = ComboBoxStyle.DropDown,
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(42, 42, 50),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Size = new Size(58, 22),
                Visible = false,
                TabStop = false
            };
            for (int i = 0; i < FontSizePresets.Length; i++) {
                _fontSizeCombo.Items.Add(FontSizePresets[i].ToString());
            }
            _fontSizeCombo.Text = ((int)_textFontSize).ToString();
            _fontSizeCombo.SelectedIndexChanged += OnFontSizeComboSelected;
            _fontSizeCombo.KeyDown += OnFontSizeComboKeyDown;
            _fontSizeCombo.Leave += (s, e) => ApplyFontSizeFromCombo(false);
            Controls.Add(_fontSizeCombo);

            Point screenCursor = Cursor.Position;
            _mousePos = PointToClient(screenCursor);
            _hoverRect = ToClientRect(WindowDetector.HitTest(_windowRects, screenCursor, virtualScreen));

            if (initialSelectionScreenRect.HasValue) {
                Rectangle sel = ToClientRect(initialSelectionScreenRect.Value);
                sel.Intersect(new Rectangle(0, 0, virtualScreen.Width, virtualScreen.Height));
                if (sel.Width >= 5 && sel.Height >= 5) {
                    _selection = sel;
                    _mode = Mode.Selected;
                    _activeTool = DrawTool.Select;
                }
            }
            SyncOverlayControls();
        }

        private Rectangle ToClientRect(Rectangle screenRect) {
            return new Rectangle(
                screenRect.X - _virtualScreen.X,
                screenRect.Y - _virtualScreen.Y,
                screenRect.Width,
                screenRect.Height
            );
        }

        private Point ToScreenPoint(Point clientPt) {
            return new Point(clientPt.X + _virtualScreen.X, clientPt.Y + _virtualScreen.Y);
        }

        private Color SamplePixel(Point clientPt) {
            int x = Math.Max(0, Math.Min(_screenBitmap.Width - 1, clientPt.X));
            int y = Math.Max(0, Math.Min(_screenBitmap.Height - 1, clientPt.Y));
            return _screenBitmap.GetPixel(x, y);
        }

        private static float GetEraserRadius(int sizeLevel) {
            if (sizeLevel <= 0) return 10f;
            if (sizeLevel == 1) return 18f;
            return 28f;
        }

        private bool ShouldShowSubbar() {
            if (_recordPickerMode) return false;
            return _activeTool != DrawTool.Select || _selectedText != null || _editingText != null;
        }

        private bool ShouldShowFontSizeControl() {
            if (_recordPickerMode) return false;
            return _activeTool == DrawTool.Text || _selectedText != null || _editingText != null;
        }

        private void PushUndoSnapshot() {
            var snap = new List<Annotation>(_annotations.Count);
            for (int i = 0; i < _annotations.Count; i++) {
                snap.Add(_annotations[i].Clone());
            }
            _undoStack.Add(snap);
            if (_undoStack.Count > MaxUndoSteps) {
                _undoStack.RemoveAt(0);
            }
        }

        private void SyncOverlayControls() {
            bool showBars = (_mode == Mode.Selected && !_isMovingSelection && _resizeHandle == HandlePos.None && _activeAnnotation == null && !_isErasing);
            if (showBars) {
                LayoutToolbar();
                SyncFontSizeComboPlacement();
            } else {
                _toolbarRect = Rectangle.Empty;
                _subbarRect = Rectangle.Empty;
                _toolbarButtons.Clear();
                if (_fontSizeCombo.Visible) _fontSizeCombo.Visible = false;
            }
        }

        private bool IsActionActive(ToolbarAction action) {
            return (action == ToolbarAction.Rect && _activeTool == DrawTool.Rect) ||
                   (action == ToolbarAction.Ellipse && _activeTool == DrawTool.Ellipse) ||
                   (action == ToolbarAction.Arrow && _activeTool == DrawTool.Arrow) ||
                   (action == ToolbarAction.Brush && _activeTool == DrawTool.Brush) ||
                   (action == ToolbarAction.Text && _activeTool == DrawTool.Text) ||
                   (action == ToolbarAction.Mosaic && _activeTool == DrawTool.Mosaic) ||
                   (action == ToolbarAction.Eraser && _activeTool == DrawTool.Eraser);
        }

        private string FormatHotkeyHint(string id, string fallback) {
            if (_hotkeys == null) return fallback;
            HotkeyBinding b = _hotkeys.GetBinding(id);
            return b.IsValid ? b.ToConfigString() : fallback;
        }

        private bool MatchesHotkey(string id, KeyEventArgs e, Keys fallbackKey, bool fbCtrl, bool fbAlt, bool fbShift) {
            if (_hotkeys != null) {
                return _hotkeys.Matches(id, e);
            }
            if (fallbackKey == Keys.ShiftKey && !fbCtrl && !fbAlt && !fbShift) {
                return HotkeyBinding.NormalizeKey(e.KeyCode) == Keys.ShiftKey && !e.Control && !e.Alt;
            }
            return HotkeyBinding.NormalizeKey(e.KeyCode) == fallbackKey &&
                   e.Control == fbCtrl && e.Alt == fbAlt && e.Shift == fbShift;
        }

        private void ResetToPicking() {
            CancelTextEdit();
            _annotations.Clear();
            _undoStack.Clear();
            _selectedText = null;
            _activeAnnotation = null;
            _activeTool = DrawTool.Select;
            _selection = Rectangle.Empty;
            _mode = Mode.Picking;
            SyncOverlayControls();
            Invalidate();
        }

        private Bitmap RenderFinalBitmap() {
            if (_editingText != null) {
                CommitTextEdit();
            }
            var bmp = new Bitmap(_selection.Width, _selection.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp)) {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawImage(
                    _screenBitmap,
                    new Rectangle(0, 0, _selection.Width, _selection.Height),
                    _selection,
                    GraphicsUnit.Pixel
                );
                Point offset = new Point(-_selection.X, -_selection.Y);
                if (_showCapturedCursor && _capturedCursor != null) {
                    _capturedCursor.DrawOnto(g, offset);
                }
                for (int i = 0; i < _annotations.Count; i++) {
                    _annotations[i].Draw(g, offset, _mosaicSource);
                }
            }
            return bmp;
        }

        private void CompleteAndCopy() {
            if (_selection.Width < 1 || _selection.Height < 1) return;
            using (Bitmap result = RenderFinalBitmap()) {
                try { Clipboard.SetImage(result); } catch { }
            }
            Close();
        }

        private void PinCapture() {
            if (_selection.Width < 1 || _selection.Height < 1) return;
            Point screenLoc = ToScreenPoint(_selection.Location);
            Bitmap result = RenderFinalBitmap();
            Close();
            if (_onPin != null) {
                _onPin(result, screenLoc);
            } else {
                result.Dispose();
            }
        }

        private void StartScrollCapture() {
            if (_selection.Width < 24 || _selection.Height < 48) return;
            Rectangle screenRect = new Rectangle(
                _selection.X + _virtualScreen.X,
                _selection.Y + _virtualScreen.Y,
                _selection.Width,
                _selection.Height
            );
            Close();
            if (_onScroll != null) {
                _onScroll(screenRect);
            }
        }

        private void StartRegionDelayCapture() {
            if (_selection.Width < 5 || _selection.Height < 5) return;
            Rectangle screenRect = new Rectangle(
                _selection.X + _virtualScreen.X,
                _selection.Y + _virtualScreen.Y,
                _selection.Width,
                _selection.Height
            );
            Close();
            if (_onDelayCapture != null) {
                _onDelayCapture(screenRect);
            }
        }

        private void StartRegionRecording() {
            if (_selection.Width < 16 || _selection.Height < 16) return;
            Rectangle screenRect = new Rectangle(
                _selection.X + _virtualScreen.X,
                _selection.Y + _virtualScreen.Y,
                _selection.Width,
                _selection.Height
            );
            Close();
            if (_onStartRecord != null) {
                _onStartRecord(screenRect);
            }
        }

        private void RunOcr() {
            if (_selection.Width < 1 || _selection.Height < 1) return;
            Bitmap result = RenderFinalBitmap();
            Close();
            if (_onOcr != null) {
                _onOcr(result);
            } else {
                result.Dispose();
            }
        }

        private void SaveCapture() {
            if (_selection.Width < 1 || _selection.Height < 1) return;
            using (Bitmap result = RenderFinalBitmap()) {
                if (SaveImageDialogHelper.ShowAndSave(this, result)) {
                    Close();
                }
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                _caretBlinkTimer.Stop();
                _caretBlinkTimer.Dispose();
                _toolTip.Dispose();
                if (_capturedCursor != null) _capturedCursor.Dispose();
                _mosaicSource.Dispose();
                _screenBitmap.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}