using System;
using System.Drawing;
using System.Windows.Forms;

namespace PersonalHub.Modules.Screenshot {
    internal sealed partial class CaptureOverlayForm {
        private void SyncFontSizeCombo(float fontSize) {
            _updatingFontCombo = true;
            try {
                _fontSizeCombo.Text = ((int)Math.Round(TextAnnotation.ClampFontSize(fontSize))).ToString();
            } finally {
                _updatingFontCombo = false;
            }
        }

        private void OnFontSizeComboSelected(object sender, EventArgs e) {
            if (_updatingFontCombo) return;
            ApplyFontSizeFromCombo(true);
        }

        private void OnFontSizeComboKeyDown(object sender, KeyEventArgs e) {
            if (e.KeyCode == Keys.Enter) {
                ApplyFontSizeFromCombo(true);
                e.Handled = true;
                e.SuppressKeyPress = true;
            } else if (e.KeyCode == Keys.Escape) {
                SyncFontSizeCombo(_editingText != null ? _editingText.FontSize : (_selectedText != null ? _selectedText.FontSize : _textFontSize));
                ReturnFocusAfterCombo();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        private void ApplyFontSizeFromCombo(bool restoreFocus) {
            float parsed;
            if (!float.TryParse(_fontSizeCombo.Text.Trim(), out parsed)) {
                SyncFontSizeCombo(_editingText != null ? _editingText.FontSize : (_selectedText != null ? _selectedText.FontSize : _textFontSize));
                if (restoreFocus) ReturnFocusAfterCombo();
                return;
            }
            float clamped = TextAnnotation.ClampFontSize(parsed);
            _textFontSize = clamped;
            SyncFontSizeCombo(clamped);

            if (_editingText != null) {
                _editingText.FontSize = clamped;
                Invalidate();
            } else if (_selectedText != null && Math.Abs(_selectedText.FontSize - clamped) > 0.1f) {
                PushUndoSnapshot();
                _selectedText.FontSize = clamped;
                Invalidate();
            }

            if (restoreFocus) {
                ReturnFocusAfterCombo();
            }
        }

        private void ReturnFocusAfterCombo() {
            if (_editingText != null) {
                _imeProxyBox.Focus();
            } else {
                Focus();
            }
        }

        private void OnImeProxyTextChanged(object sender, EventArgs e) {
            if (_syncingImeText || _editingText == null) return;
            _editingText.Text = _imeProxyBox.Text;
            _caretVisible = true;
            UpdateImeProxyLocation();
            Invalidate();
        }

        private void OnImeProxyKeyDown(object sender, KeyEventArgs e) {
            if (_editingText == null) return;
            if (e.KeyCode == Keys.Escape) {
                CancelTextEdit();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (e.Control && e.KeyCode == Keys.Enter) {
                CommitTextEdit();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            _caretVisible = true;
        }

        private void UpdateImeProxyLocation() {
            if (_editingText == null) return;
            using (var tmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(tmp)) {
                PointF caretPos;
                float lineH;
                ComputeCaretPosition(g, _editingText, _imeProxyBox.SelectionStart, out caretPos, out lineH);
                int imeX = Math.Max(0, Math.Min(ClientSize.Width - 2, (int)Math.Round(caretPos.X)));
                int imeY = Math.Max(0, Math.Min(ClientSize.Height - 2, (int)Math.Round(caretPos.Y + lineH)));
                if (_imeProxyHost.Location.X != imeX || _imeProxyHost.Location.Y != imeY) {
                    _imeProxyHost.Location = new Point(imeX, imeY);
                    Color under = SamplePixel(new Point(imeX, imeY));
                    _imeProxyBox.BackColor = under;
                    _imeProxyHost.BackColor = under;
                }
            }
        }

        private void BeginNewText(Point pt) {
            CommitTextEdit();
            _selectedText = null;
            _editingExistingTarget = null;
            _editingOriginalBackup = null;
            _editingText = new TextAnnotation(_activeColor, _textFontSize, pt, string.Empty);
            SyncFontSizeCombo(_textFontSize);
            ActivateImeProxy(string.Empty);
            UpdateImeProxyLocation();
            SyncOverlayControls();
            Invalidate();
        }

        private void BeginEditExistingText(TextAnnotation existing) {
            CommitTextEdit();
            _selectedText = null;
            _editingExistingTarget = existing;
            _editingOriginalBackup = (TextAnnotation)existing.Clone();
            _editingText = (TextAnnotation)existing.Clone();
            _activeColor = _editingText.Color;
            _textFontSize = _editingText.FontSize;
            SyncFontSizeCombo(_editingText.FontSize);
            ActivateImeProxy(_editingText.Text);
            UpdateImeProxyLocation();
            SyncOverlayControls();
            Invalidate();
        }

        private void ActivateImeProxy(string initialText) {
            _syncingImeText = true;
            try {
                _imeProxyBox.Text = initialText ?? string.Empty;
                _imeProxyBox.SelectionStart = _imeProxyBox.Text.Length;
                _imeProxyBox.SelectionLength = 0;
            } finally {
                _syncingImeText = false;
            }
            _imeProxyHost.Visible = true;
            _imeProxyBox.Focus();
            _caretVisible = true;
            _caretBlinkTimer.Start();
        }

        private void DeactivateImeProxy() {
            _caretBlinkTimer.Stop();
            _imeProxyHost.Visible = false;
            Focus();
        }

        private void CommitTextEdit() {
            TextAnnotation editing = _editingText;
            if (editing == null) return;
            TextAnnotation existing = _editingExistingTarget;

            _editingText = null;
            _editingExistingTarget = null;
            _editingOriginalBackup = null;
            DeactivateImeProxy();

            string finalText = editing.Text;
            if (existing != null) {
                bool changed =
                    existing.Text != finalText ||
                    existing.Location != editing.Location ||
                    Math.Abs(existing.FontSize - editing.FontSize) > 0.1f ||
                    existing.Color.ToArgb() != editing.Color.ToArgb();

                if (string.IsNullOrWhiteSpace(finalText)) {
                    PushUndoSnapshot();
                    _annotations.Remove(existing);
                    _selectedText = null;
                } else if (changed) {
                    PushUndoSnapshot();
                    existing.Text = finalText;
                    existing.Location = editing.Location;
                    existing.FontSize = editing.FontSize;
                    existing.Color = editing.Color;
                    _selectedText = existing;
                } else {
                    _selectedText = existing;
                }
            } else if (!string.IsNullOrWhiteSpace(finalText)) {
                PushUndoSnapshot();
                _annotations.Add(editing);
                _selectedText = editing;
            }

            SyncOverlayControls();
            Invalidate();
        }

        private void CancelTextEdit() {
            if (_editingText == null) return;
            TextAnnotation existing = _editingExistingTarget;
            _editingText = null;
            _editingExistingTarget = null;
            _editingOriginalBackup = null;
            _selectedText = existing;
            DeactivateImeProxy();
            SyncOverlayControls();
            Invalidate();
        }
    }
}