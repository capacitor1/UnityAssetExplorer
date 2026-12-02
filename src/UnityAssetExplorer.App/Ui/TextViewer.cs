using System.Runtime.InteropServices;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Read-only, source-backed text/hex surface. Viewport reads and clipboard preparation run in
/// tracked workers; painting never reads a file or formats a whole long line.
/// </summary>
internal sealed class TextViewer : Control
{
    private readonly BackgroundWorkScope _reads = new();
    private readonly ContextMenuStrip _menu = new();
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _documentCancellation;
    private IPreviewTextDocument? _document;
    private PreviewTextDocument? _owned;
    private string? _infoText;
    private string[] _lines = [];
    private long _top, _left, _loadedTop, _loadedLeft;
    private int _generation;
    private int _charWidth;
    private bool _selecting, _verticalDrag, _horizontalDrag;
    private int _dragAnchor;
    private long _dragPosition;
    private PreviewTextPosition _anchor, _caret;
    private readonly bool _initialized;

    public TextViewer()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        Font = UiFonts.Mono;
        Cursor = Cursors.IBeam;
        TabStop = true;
        var copy = new ToolStripMenuItem(AppI18n.T("app.text.copy"), null, (_, _) => CopySelection());
        var all = new ToolStripMenuItem(AppI18n.T("app.text.selectAll"), null, (_, _) => SelectAllText());
        _menu.Items.AddRange([copy, all]);
        ContextMenuStrip = _menu;
        _initialized = true;
    }

    public event Action<Exception>? ReadFailed;
    public event Action? WindowReady;
    public bool HasDocument => _document is not null;
    public long TopLine => _top;
    public long LeftColumn => _left;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? InfoText
    {
        get => _infoText;
        set { if (!string.Equals(_infoText, value, StringComparison.Ordinal)) { _infoText = value; Invalidate(); } }
    }
    public Task WhenIdleAsync() => _reads.WhenIdleAsync();
    private int BarSize => Math.Max(1, (int)Math.Round(14 * DeviceDpi / 96d));
    private int LineHeight => Math.Max(1, Font.Height);
    private int CharWidth => _charWidth > 0 ? _charWidth : _charWidth = Math.Max(1,
        TextRenderer.MeasureText("W", Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width);
    private Rectangle TextArea => new(0, 0, Math.Max(0, Width - BarSize), Math.Max(0, Height - BarSize));
    private int VisibleLines => Math.Max(1, TextArea.Height / LineHeight);
    private int VisibleColumns => Math.Max(1, TextArea.Width / CharWidth);

    /// <summary>Borrows the document. Its owner must await reads before releasing its sources.</summary>
    public void SetDocument(IPreviewTextDocument? document)
    {
        CancelRead();
        _documentCancellation?.Cancel(); _documentCancellation?.Dispose();
        _documentCancellation = document is null ? null : new();
        var previous = _owned;
        _owned = null;
        if (previous is not null) _ = ReleaseOwnedAsync(previous, _reads.WhenIdleAsync());
        _document = document;
        _lines = [];
        _top = _left = 0;
        _anchor = _caret = default;
        RequestWindow();
        Invalidate();
    }

    public void SetText(string? text)
    {
        var document = PreviewTextDocument.FromString(text ?? string.Empty);
        SetDocument(document);
        _owned = document;
    }
    public void Clear() => SetDocument(null);

    private void CancelRead()
    {
        _generation++;
        _request?.Cancel();
        _request?.Dispose();
        _request = null;
    }

    private void RequestWindow()
    {
        if (!_initialized || !IsHandleCreated || !Visible || IsDisposed || _document is null) return;
        _top = Math.Clamp(_top, 0, Math.Max(0, _document.LineCount - VisibleLines));
        _left = Math.Clamp(_left, 0, Math.Max(0, _document.MaxColumns - VisibleColumns));
        CancelRead();
        _request = CancellationTokenSource.CreateLinkedTokenSource(_documentCancellation!.Token);
        var token = _request.Token;
        var generation = _generation;
        var document = _document;
        var top = _top; var left = _left;
        _ = LoadWindowAsync(document, top, left, VisibleLines + 1, VisibleColumns + 2, generation, token);
    }

    private async Task LoadWindowAsync(IPreviewTextDocument document, long top, long left, int rows, int columns,
        int generation, CancellationToken cancellationToken)
    {
        try
        {
            var lines = await _reads.Run(token => document.ReadWindow(top, left, rows, columns, token), cancellationToken);
            if (IsDisposed || cancellationToken.IsCancellationRequested || generation != _generation) return;
            _lines = lines; _loadedTop = top; _loadedLeft = left;
            Invalidate();
            WindowReady?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { if (!IsDisposed && generation == _generation) ReadFailed?.Invoke(ex); }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RequestWindow(); }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) RequestWindow(); else CancelRead();
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); RequestWindow(); }
    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        _charWidth = 0;
        RequestWindow();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.Clear(BackColor);
        var area = TextArea;
        if (_loadedTop == _top && _loadedLeft == _left && area.Width > 0 && area.Height > 0)
        {
            var start = _anchor < _caret ? _anchor : _caret;
            var end = _anchor < _caret ? _caret : _anchor;
            e.Graphics.SetClip(area);
            for (var i = 0; i < _lines.Length; i++)
            {
                var line = _top + i;
                var y = i * LineHeight;
                if (y >= area.Bottom) break;
                var text = _lines[i];
                var from = line == start.Line ? start.Column : 0;
                var to = line == end.Line ? end.Column : long.MaxValue;
                var selected = start != end && line >= start.Line && line <= end.Line;
                var first = selected ? (int)Math.Clamp(from - _left, 0, text.Length) : 0;
                var last = selected ? (int)Math.Clamp(to - _left, 0, text.Length) : 0;
                DrawRun(e.Graphics, text.AsSpan(0, first), 0, y, ForeColor);
                if (last > first)
                {
                    e.Graphics.FillRectangle(SystemBrushes.Highlight, first * CharWidth, y,
                        (last - first) * CharWidth, LineHeight);
                    DrawRun(e.Graphics, text.AsSpan(first, last - first), first * CharWidth, y, SystemColors.HighlightText);
                }
                DrawRun(e.Graphics, text.AsSpan(last), last * CharWidth, y, ForeColor);
                if (Focused && _anchor == _caret && _caret.Line == line)
                {
                    var x = (_caret.Column - _left) * CharWidth;
                    if (x >= 0 && x < area.Width) e.Graphics.DrawLine(SystemPens.WindowText, (float)x, y, (float)x, y + LineHeight - 1);
                }
            }
            e.Graphics.ResetClip();
        }
        DrawBars(e.Graphics);
        e.Graphics.DrawRectangle(SystemPens.ControlDark, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
        PreviewInfoOverlay.Draw(e.Graphics, _infoText, ClientSize.Width, ClientSize.Height);
    }

    private void DrawRun(Graphics graphics, ReadOnlySpan<char> text, int x, int y, Color color)
    {
        if (text.IsEmpty) return;
        TextRenderer.DrawText(graphics, text.ToString(), Font, new Point(x, y), color,
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);
    }

    private (Rectangle Track, Rectangle Thumb, long Range) Bar(bool vertical)
    {
        var track = vertical ? new Rectangle(Width - BarSize, 0, BarSize, Math.Max(0, Height - BarSize)) :
            new Rectangle(0, Height - BarSize, Math.Max(0, Width - BarSize), BarSize);
        var length = vertical ? track.Height : track.Width;
        var total = Math.Max(1, vertical ? _document?.LineCount ?? 1 : _document?.MaxColumns ?? 1);
        var view = Math.Min(total, vertical ? VisibleLines : VisibleColumns);
        var range = total - view;
        var thumbLength = Math.Min(length, Math.Max(BarSize, (int)(length * ((double)view / total))));
        var position = range == 0 ? 0 : (int)((vertical ? _top : _left) * (double)(length - thumbLength) / range);
        var thumb = vertical ? new Rectangle(track.X, position, track.Width, thumbLength) :
            new Rectangle(position, track.Y, thumbLength, track.Height);
        return (track, thumb, range);
    }

    private void DrawBars(Graphics graphics)
    {
        foreach (var vertical in new[] { true, false })
        {
            var (track, thumb, _) = Bar(vertical);
            graphics.FillRectangle(SystemBrushes.Control, track);
            graphics.DrawRectangle(SystemPens.ControlDark, track.X, track.Y,
                Math.Max(0, track.Width - 1), Math.Max(0, track.Height - 1));
            graphics.FillRectangle(SystemBrushes.ControlDark, thumb);
            graphics.DrawRectangle(SystemPens.ControlDarkDark, thumb.X, thumb.Y,
                Math.Max(0, thumb.Width - 1), Math.Max(0, thumb.Height - 1));
        }
    }

    private void ScrollTo(long top, long left)
    {
        if (_document is null) return;
        _top = Math.Clamp(top, 0, Math.Max(0, _document.LineCount - VisibleLines));
        _left = Math.Clamp(left, 0, Math.Max(0, _document.MaxColumns - VisibleColumns));
        RequestWindow();
        Invalidate();
    }

    private PreviewTextPosition HitText(Point point)
    {
        var line = Math.Clamp(_top + Math.Max(0, point.Y) / LineHeight, 0, Math.Max(0, (_document?.LineCount ?? 1) - 1));
        var column = Math.Clamp(_left + Math.Max(0, point.X) / CharWidth, 0, _document?.MaxColumns ?? 0);
        return new(line, column);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); Focus();
        if (_document is null || e.Button != MouseButtons.Left) return;
        var vertical = e.X >= Width - BarSize;
        var horizontal = e.Y >= Height - BarSize;
        if (vertical || horizontal)
        {
            var (_, thumb, _) = Bar(vertical);
            if (thumb.Contains(e.Location))
            {
                _verticalDrag = vertical; _horizontalDrag = !vertical;
                _dragAnchor = vertical ? e.Y : e.X;
                _dragPosition = vertical ? _top : _left;
                Capture = true;
            }
            else if (vertical) ScrollTo(_top + (e.Y < thumb.Top ? -VisibleLines : VisibleLines), _left);
            else ScrollTo(_top, _left + (e.X < thumb.Left ? -VisibleColumns : VisibleColumns));
            return;
        }
        _caret = HitText(e.Location);
        if ((ModifierKeys & Keys.Shift) == 0) _anchor = _caret;
        _selecting = true; Capture = true; Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_document is null) return;
        if (_verticalDrag || _horizontalDrag)
        {
            var vertical = _verticalDrag;
            var (track, thumb, range) = Bar(vertical);
            var travel = Math.Max(1, vertical ? track.Height - thumb.Height : track.Width - thumb.Width);
            var target = _dragPosition + (double)((vertical ? e.Y : e.X) - _dragAnchor) * range / travel;
            var position = (long)Math.Clamp(target, 0, range);
            if (vertical) ScrollTo(position, _left); else ScrollTo(_top, position);
        }
        else if (_selecting) { _caret = HitText(e.Location); Invalidate(); }
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e); _selecting = _verticalDrag = _horizontalDrag = false; Capture = false;
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta == 0) return;
        var lines = SystemInformation.MouseWheelScrollLines;
        if (lines < 0) lines = VisibleLines;
        if ((ModifierKeys & Keys.Shift) != 0) ScrollTo(_top, _left - Math.Sign(e.Delta) * 8);
        else ScrollTo(_top - Math.Sign(e.Delta) * lines, _left);
    }
    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is
        Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_document is null) return;
        if (e.Control && e.KeyCode == Keys.C) { CopySelection(); e.SuppressKeyPress = true; return; }
        if (e.Control && e.KeyCode == Keys.A) { SelectAllText(); e.SuppressKeyPress = true; return; }
        var line = _caret.Line; var column = _caret.Column;
        switch (e.KeyCode)
        {
            case Keys.Up: line--; break;
            case Keys.Down: line++; break;
            case Keys.Left: column--; break;
            case Keys.Right: column++; break;
            case Keys.PageUp: line -= VisibleLines; break;
            case Keys.PageDown: line += VisibleLines; break;
            case Keys.Home: column = 0; if (e.Control) line = 0; break;
            case Keys.End: column = _document.MaxColumns; if (e.Control) line = _document.LineCount - 1; break;
            default: return;
        }
        _caret = new(Math.Clamp(line, 0, _document.LineCount - 1), Math.Clamp(column, 0, _document.MaxColumns));
        if (!e.Shift) _anchor = _caret;
        var top = _caret.Line < _top ? _caret.Line : _caret.Line >= _top + VisibleLines ? _caret.Line - VisibleLines + 1 : _top;
        var left = _caret.Column < _left ? _caret.Column : _caret.Column >= _left + VisibleColumns ? _caret.Column - VisibleColumns + 1 : _left;
        ScrollTo(top, left);
        e.SuppressKeyPress = true;
    }

    private void SelectAllText()
    {
        if (_document is null) return;
        _anchor = default;
        _caret = new(_document.LineCount - 1, _document.MaxColumns);
        Invalidate();
    }
    private async void CopySelection()
    {
        var document = _document;
        if (document is null || _anchor == _caret) return;
        var start = _anchor; var end = _caret;
        try
        {
            var text = await _reads.Run(token => document.ReadSelection(start, end, token), _documentCancellation!.Token);
            if (!IsDisposed && text.Length > 0) Clipboard.SetText(text);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (ExternalException ex) { if (!IsDisposed) ReadFailed?.Invoke(ex); }
        catch (Exception ex) { if (!IsDisposed) ReadFailed?.Invoke(ex); }
    }

    private static async Task ReleaseOwnedAsync(PreviewTextDocument document, Task idle)
    {
        await idle.ConfigureAwait(false);
        document.Dispose();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelRead();
            _documentCancellation?.Cancel(); _documentCancellation?.Dispose();
            if (_owned is { } owned) _ = ReleaseOwnedAsync(owned, _reads.DisposeAsync().AsTask());
            else _ = _reads.DisposeAsync().AsTask();
            _owned = null; _document = null; _menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
