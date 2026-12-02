using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Event-driven, double-buffered image viewport. Original-size/zoom reads the actual source
/// rectangle, not a previously decoded thumbnail. Only visible pixels/mips are decoded.
/// </summary>
internal sealed class ImageViewer : Control
{
    private readonly BackgroundWorkScope _reads = new();
    private readonly ContextMenuStrip _menu = new();
    private IPreviewImageSource? _source;
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _sourceCancellation;
    private Bitmap? _frame;
    private string? _infoText;
    private double _zoom = 1;
    private double _x, _y;
    private bool _fit = true, _dragging;
    private readonly bool _initialized;
    private Point _dragStart;
    private double _dragX, _dragY;
    private int _generation;
    private int _channels = 15;
    private readonly ToolStripMenuItem[] _channelItems = new ToolStripMenuItem[4];
    private PreviewImageRequest _loaded;
    private PreviewImageRequest? _pending;
    private int _loadedChannels = 15;

    public ImageViewer()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = SystemColors.ControlDark;
        TabStop = true;
        _menu.Items.Add(AppI18n.T("app.image.copy"), null, (_, _) => CopyImage());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(AppI18n.T("app.image.fit"), null, (_, _) => FitToWindow());
        _menu.Items.Add(AppI18n.T("app.image.actual"), null, (_, _) => ActualSize());
        var channels = new ToolStripMenuItem(AppI18n.T("app.image.channels"));
        string[] names = ["B", "G", "R", "A"];
        int[] bits = [4, 2, 1, 8];
        for (var i = 0; i < names.Length; i++)
        {
            var bit = bits[i];
            var item = new ToolStripMenuItem(names[i]) { Checked = true, CheckOnClick = true };
            item.CheckedChanged += (_, _) => SetChannel(bit, item.Checked, updateItem: false);
            _channelItems[i] = item;
            channels.DropDownItems.Add(item);
        }
        _menu.Items.Add(channels);
        ContextMenuStrip = _menu;
        _initialized = true;
    }

    public event Action<Exception>? ReadFailed;
    public event Action? FrameReady;
    public bool HasImage => _frame is not null;
    public int OriginalWidth => _source?.Width ?? 0;
    public int OriginalHeight => _source?.Height ?? 0;
    public double Zoom => _zoom;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? InfoText
    {
        get => _infoText;
        set { if (!string.Equals(_infoText, value, StringComparison.Ordinal)) { _infoText = value; Invalidate(); } }
    }
    public Task WhenIdleAsync() => _reads.WhenIdleAsync();

    /// <summary>Borrows the source; its owner waits for active reads before disposing the session.</summary>
    public void SetSource(IPreviewImageSource? source)
    {
        CancelRead();
        _sourceCancellation?.Cancel(); _sourceCancellation?.Dispose();
        _sourceCancellation = source is null ? null : new();
        _source = source;
        _frame?.Dispose(); _frame = null;
        _pending = null;
        _fit = true; _zoom = 1;
        UpdateFit(); RequestPixels(); Invalidate();
    }

    public void FitToWindow() { _fit = true; UpdateFit(); RequestPixels(); Invalidate(); }
    /// <summary>
    /// Re-reads the same source after it mutated underneath (a volume depth change). Zoom, pan and
    /// the current channels are preserved, and the previous frame stays visible while the new one
    /// loads.
    /// </summary>
    public void RefreshSource()
    {
        if (_source is null) return;
        _pending = null;
        RequestPixels(force: true);
        Invalidate();
    }
    public void ActualSize()
    {
        if (_source is null) return;
        _fit = false; _zoom = 1;
        Center(); RequestPixels(force: true); Invalidate();
    }
    private void UpdateFit()
    {
        if (!_fit || _source is null || Width <= 0 || Height <= 0) return;
        _zoom = Math.Min(1, Math.Min((double)Width / Math.Max(1, _source.Width), (double)Height / Math.Max(1, _source.Height)));
        Center();
    }
    private void Center()
    {
        _x = (Width - (_source?.Width ?? 0) * _zoom) / 2;
        _y = (Height - (_source?.Height ?? 0) * _zoom) / 2;
    }
    private void CancelRead()
    {
        _generation++;
        _request?.Cancel(); _request?.Dispose(); _request = null;
    }
    private void RequestPixels(bool force = false)
    {
        if (!_initialized || !IsHandleCreated || !Visible || IsDisposed || _source is null || Width <= 0 || Height <= 0) return;
        var left = Math.Max(0, -_x / _zoom);
        var top = Math.Max(0, -_y / _zoom);
        var right = Math.Min(_source.Width, (Width - _x) / _zoom);
        var bottom = Math.Min(_source.Height, (Height - _y) / _zoom);
        if (right <= left || bottom <= top) return;
        var request = new PreviewImageRequest(left, top, right - left, bottom - top,
            Math.Max(1, (int)Math.Ceiling((right - left) * _zoom)), Math.Max(1, (int)Math.Ceiling((bottom - top) * _zoom)));
        if (!force && (_pending == request || (_frame is not null && _loaded == request && _loadedChannels == _channels))) return;
        CancelRead(); _request = CancellationTokenSource.CreateLinkedTokenSource(_sourceCancellation!.Token); _pending = request;
        _ = LoadPixelsAsync(_source, request, _channels, _generation, _request.Token);
    }
    private async Task LoadPixelsAsync(IPreviewImageSource source, PreviewImageRequest request, int channels,
        int generation, CancellationToken cancellationToken)
    {
        Bitmap? frame = null;
        try
        {
            frame = await _reads.Run(token =>
            {
                var pixels = source.ReadPixels(request, token);
                ApplyChannels(pixels.Rgba, channels, token);
                token.ThrowIfCancellationRequested();
                return BitmapFactory.FromRgba(pixels.Rgba, pixels.Width, pixels.Height);
            }, cancellationToken);
            if (IsDisposed || generation != _generation || cancellationToken.IsCancellationRequested) return;
            var previous = _frame; _frame = frame; frame = null; previous?.Dispose();
            _loaded = request; _loadedChannels = channels; _pending = null;
            Invalidate();
            FrameReady?.Invoke();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            if (!IsDisposed && generation == _generation) { _pending = null; ReadFailed?.Invoke(ex); }
        }
        finally { frame?.Dispose(); }
    }
    private void SetChannel(int bit, bool enabled, bool updateItem)
    {
        _channels = enabled ? _channels | bit : _channels & ~bit;
        if (updateItem)
        {
            var index = bit switch { 4 => 0, 2 => 1, 1 => 2, _ => 3 };
            _channelItems[index].Checked = enabled;
        }

        RequestPixels(force: true);
        Invalidate();
    }

    private string? ComposeInfo()
    {
        if (string.IsNullOrWhiteSpace(_infoText)) return null;
        string channels;
        if (_channels == 0) channels = AppI18n.T("common.none");
        else
        {
            Span<char> names = stackalloc char[4];
            var count = 0;
            if ((_channels & 4) != 0) names[count++] = 'B';
            if ((_channels & 2) != 0) names[count++] = 'G';
            if ((_channels & 1) != 0) names[count++] = 'R';
            if ((_channels & 8) != 0) names[count++] = 'A';
            channels = new string(names[..count]);
        }

        return _infoText + "\n" + AppI18n.T("app.image.channelsLabel", channels);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.Control) != 0 && (keyData & Keys.Alt) == 0 && (keyData & Keys.Shift) == 0)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.R: SetChannel(1, (_channels & 1) == 0, updateItem: true); return true;
                case Keys.G: SetChannel(2, (_channels & 2) == 0, updateItem: true); return true;
                case Keys.B: SetChannel(4, (_channels & 4) == 0, updateItem: true); return true;
                case Keys.A: SetChannel(8, (_channels & 8) == 0, updateItem: true); return true;
            }
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static void ApplyChannels(Span<byte> pixels, int channels, CancellationToken cancellationToken)
    {
        if (channels == 15) return;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            var alphaOnly = channels == 8;
            var disabled = alphaOnly ? 255 : 0;
            if ((channels & 1) == 0) pixels[i] = (byte)disabled;
            if ((channels & 2) == 0) pixels[i + 1] = (byte)disabled;
            if ((channels & 4) == 0) pixels[i + 2] = (byte)disabled;
            if ((channels & 8) == 0) pixels[i + 3] = 255;
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); e.Graphics.Clear(BackColor);
        if (_source is not null && _frame is not null)
        {
            var target = new RectangleF((float)(_x + _loaded.X * _zoom), (float)(_y + _loaded.Y * _zoom),
                (float)(_loaded.Width * _zoom), (float)(_loaded.Height * _zoom));
            e.Graphics.InterpolationMode = _zoom >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(_frame, target);
        }
        PreviewInfoOverlay.Draw(e.Graphics, ComposeInfo(), ClientSize.Width, ClientSize.Height);
        e.Graphics.DrawRectangle(SystemPens.ControlDarkDark, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RequestPixels(); }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) RequestPixels(); else { CancelRead(); _pending = null; }
    }
    protected override void OnResize(EventArgs e) { base.OnResize(e); UpdateFit(); RequestPixels(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e); Focus();
        if (_source is null || e.Button is not (MouseButtons.Left or MouseButtons.Middle)) return;
        _fit = false; _dragging = true; _dragStart = e.Location; _dragX = _x; _dragY = _y;
        Capture = true; Cursor = Cursors.Hand;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _x = _dragX + e.X - _dragStart.X; _y = _dragY + e.Y - _dragStart.Y;
        RequestPixels(); Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e); _dragging = false; Capture = false; Cursor = Cursors.Default;
    }
    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (_source is null || e.Button != MouseButtons.Left) return;
        if (_fit) ActualSize(); else FitToWindow();
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_source is null || e.Delta == 0) return;
        var next = _zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2);
        if (!double.IsFinite(next) || next <= 0) return;
        var sx = (e.X - _x) / _zoom; var sy = (e.Y - _y) / _zoom;
        _zoom = next; _fit = false; _x = e.X - sx * _zoom; _y = e.Y - sy * _zoom;
        RequestPixels(); Invalidate();
    }
    private async void CopyImage()
    {
        var source = _source;
        if (source is null) return;
        Bitmap? image = null;
        try
        {
            image = await _reads.Run(token =>
            {
                var pixels = source.ReadPixels(new(0, 0, source.Width, source.Height, source.Width, source.Height), token);
                return BitmapFactory.FromRgba(pixels.Rgba, pixels.Width, pixels.Height);
            }, _sourceCancellation!.Token);
            if (!IsDisposed) Clipboard.SetImage(image);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (ExternalException ex) { if (!IsDisposed) ReadFailed?.Invoke(ex); }
        catch (Exception ex) { if (!IsDisposed) ReadFailed?.Invoke(ex); }
        finally { image?.Dispose(); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelRead(); _ = _reads.DisposeAsync().AsTask(); _source = null;
            _sourceCancellation?.Cancel(); _sourceCancellation?.Dispose();
            _frame?.Dispose(); _frame = null; _menu.Dispose();
        }
        base.Dispose(disposing);
    }
}
