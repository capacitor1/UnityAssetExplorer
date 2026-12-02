using System.Globalization;
using NAudio.Wave;
using UnityAssetExplorer.Core.Assets.AudioClip;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.App.Ui;

/// <summary>Waveform + managed NAudio playback of the decoded session WAV (no FMOD, no device in Core).</summary>
/// <remarks>
/// The waveform owns the whole upper area; clip metadata is painted directly on it as a black
/// overlay so no separate title row steals vertical space. A light shadow keeps the black text
/// readable where the blue waveform bars sit under it.
/// </remarks>
internal sealed class AudioViewer : UserControl
{
    private readonly WaveformPanel _waveform = new() { Dock = DockStyle.Fill };
    private readonly Button _play = new() { Text = AppI18n.T("app.audio.play"), AutoSize = true };
    private readonly Button _stop = new() { Text = AppI18n.T("app.audio.stop"), AutoSize = true };
    private readonly TrackBar _seek = new() { Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None, Dock = DockStyle.Fill };
    private readonly TrackBar _volume = new() { Minimum = 0, Maximum = 100, Value = 100, TickStyle = TickStyle.None, Width = 120 };
    private readonly Label _time = new() { Text = "0:00 / 0:00", AutoSize = true, Padding = new(8, 6, 8, 0) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private WaveOutEvent? _output;
    private WaveStream? _reader;
    private AudioPreviewData? _data;
    private string? _infoText;
    private bool _updatingSeek;
    // Playback offset chosen before the device/reader exists: a drag before the first Play must still
    // move the playhead and start playback at the dragged position.
    private TimeSpan _pendingSeek;

    public AudioViewer()
    {
        BackColor = SystemColors.Control;
        _play.Click += (_, _) => TogglePlay();
        _stop.Click += (_, _) => Stop();
        _timer.Tick += (_, _) => UpdatePosition();
        _seek.Scroll += (_, _) => Seek();
        _seek.ValueChanged += (_, _) => OnSeekChanged();
        _volume.ValueChanged += (_, _) =>
        {
            if (_output is not null) _output.Volume = _volume.Value / 100f;
        };

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 72, ColumnCount = 5, RowCount = 2, Padding = new(8, 3, 8, 3) };
        bottom.ColumnStyles.Add(new(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new(SizeType.Absolute, 130));
        bottom.ColumnStyles.Add(new(SizeType.Percent, 100));
        bottom.RowStyles.Add(new(SizeType.Absolute, 32));
        bottom.RowStyles.Add(new(SizeType.Absolute, 32));
        bottom.Controls.Add(_play, 0, 0);
        bottom.Controls.Add(_stop, 1, 0);
        bottom.Controls.Add(new Label { Text = AppI18n.T("app.audio.volume"), AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new(8, 6, 4, 0) }, 2, 0);
        bottom.Controls.Add(_volume, 3, 0);
        bottom.Controls.Add(_time, 4, 0);
        bottom.Controls.Add(_seek, 0, 1);
        bottom.SetColumnSpan(_seek, 5);

        Controls.Add(_waveform);
        Controls.Add(bottom);
    }

    public void Clear()
    {
        Stop();
        _data = null;
        _infoText = null;
        _waveform.Peaks = [];
        _waveform.InfoText = null;
    }

    /// <summary>Set or clear the metadata overlay without disturbing playback or the waveform.</summary>
    public void SetInfoText(string? infoText)
    {
        _infoText = infoText;
        _waveform.InfoText = infoText;
    }

    public void SetAudio(AudioPreviewData data, string? infoText = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        Stop();
        _data = data;
        _infoText = infoText;
        _pendingSeek = TimeSpan.Zero;
        var decoded = data.Decoded;
        _waveform.Peaks = LoadPeaks(data);
        _waveform.InfoText = infoText;
        _play.Text = AppI18n.T("app.audio.play");
        _seek.Value = 0;
        _waveform.Position = 0;
        _time.Text = decoded is null ? "0:00" : $"0:00 / {Format(decoded.Duration)}";
        _waveform.Invalidate();
    }

    /// <summary>
    /// Waveform data for a cached clip. A fresh decode returns the peaks in memory; a cache hit
    /// reads the peaks from the pinned VFS extent, without decoding the clip again.
    /// </summary>
    private static float[] LoadPeaks(AudioPreviewData data)
    {
        return data.Decoded is { Peaks.Length: > 0 } decoded ? decoded.Peaks : [];
    }

    private void TogglePlay()
    {
        if (_data is null) return;
        if (_output is { PlaybackState: PlaybackState.Playing })
        {
            _output.Pause();
            _play.Text = AppI18n.T("app.audio.play");
            return;
        }

        try
        {
            // A stopped reader stays positioned at the end after the clip finishes. Playing again from
            // there produces no sound and no position motion, so rewind to the pending drag position.
            if (_output is null || _output.PlaybackState == PlaybackState.Stopped)
            {
                _reader = new WaveFileReader(_data.OpenWavStream());
                _output = new WaveOutEvent { Volume = _volume.Value / 100f };
                _output.Init(_reader);
                _output.PlaybackStopped += OnPlaybackStopped;
                // Resume from a playhead dragged before the first Play (or after the previous clip ended).
                if (_pendingSeek > TimeSpan.Zero && _reader.TotalTime > TimeSpan.Zero)
                    _reader.CurrentTime = Clamp(_pendingSeek, _reader.TotalTime);
            }

            // The timer is stopped by PlaybackStopped when a clip ends; starting it unconditionally here
            // keeps the seek bar and playhead advancing again on the next Play.
            _timer.Start();
            _output.Play();
            _play.Text = AppI18n.T("app.audio.pause");
            UpdatePosition();
        }
        catch (Exception ex)
        {
            // A half-initialized device or reader must not be reused by the next click.
            Stop();
            _waveform.InfoText = (_infoText is null ? string.Empty : _infoText + "\n") +
                AppI18n.T("app.audio.unavailable", ex.Message);
            _play.Text = AppI18n.T("app.audio.play");
        }
    }

    /// <summary>NAudio raises this on a device thread; marshals to the UI only while the handle is alive.</summary>
    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (IsDisposed) return;
                _play.Text = AppI18n.T("app.audio.play");
                if (_output?.PlaybackState == PlaybackState.Stopped) _timer.Stop();
                UpdatePosition();
            }));
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
            // The handle was destroyed between the check and the call.
        }
    }

    /// <summary>
    /// Dragging the seek bar always moves the playhead immediately. Without a reader the position is
    /// remembered and applied when playback starts, so a drag before the first Play is not ignored.
    /// </summary>
    private void Seek()
    {
        if (_data is null) return;
        var total = TotalTime();
        if (total <= TimeSpan.Zero)
        {
            _waveform.Position = _seek.Value / 1000.0;
            return;
        }

        var target = TimeSpan.FromMilliseconds(total.TotalMilliseconds * _seek.Value / 1000.0);
        _pendingSeek = target;
        if (_reader is not null)
        {
            try { _reader.CurrentTime = Clamp(target, total); }
            catch (InvalidOperationException) { /* reader closed by a concurrent Stop */ }
        }

        _waveform.Position = target.TotalMilliseconds / total.TotalMilliseconds;
        _time.Text = $"{Format(target)} / {Format(total)}";
    }

    /// <summary>Native Windows scroll notifications do not update Value until release; the timer is not
    /// running before Play, so the redraw is driven from ValueChanged as well.</summary>
    private void OnSeekChanged()
    {
        if (_updatingSeek || _data is null) return;
        if (_reader is null) Seek();
    }

    private void Stop()
    {
        _timer.Stop();
        var output = _output;
        _output = null;
        if (output is not null)
        {
            // Unsubscribe first: a pending device callback must never observe a disposed viewer.
            output.PlaybackStopped -= OnPlaybackStopped;
            try { output.Stop(); } catch { }
            try { output.Dispose(); } catch { }
        }

        _reader?.Dispose();
        _reader = null;
        _play.Text = AppI18n.T("app.audio.play");
        _seek.Value = 0;
        _pendingSeek = TimeSpan.Zero;
        _waveform.Position = 0;
        if (_data is not null) _time.Text = _data.Decoded is null ? "0:00" : $"0:00 / {Format(_data.Decoded.Duration)}";
    }

    private void UpdatePosition()
    {
        if (_data is null) return;
        var total = _reader?.TotalTime ?? TotalTime();
        var current = _reader?.CurrentTime ?? _pendingSeek;
        var duration = total > TimeSpan.Zero ? total : TotalTime();
        var fraction = duration > TimeSpan.Zero ? current.TotalMilliseconds / duration.TotalMilliseconds : 0;
        _updatingSeek = true;
        try
        {
            _seek.Value = Math.Clamp((int)(fraction * 1000), 0, 1000);
        }
        finally { _updatingSeek = false; }
        if (duration > TimeSpan.Zero) _time.Text = $"{Format(current)} / {Format(duration)}";
        _waveform.Position = fraction;
    }

    private TimeSpan TotalTime()
    {
        if (_reader is { TotalTime: var total } && total > TimeSpan.Zero) return total;
        if (_data is null) return TimeSpan.Zero;
        if (_data.Decoded is { Duration: var decoded } && decoded > TimeSpan.Zero) return decoded;
        return _data.Clip.Length > 0f ? TimeSpan.FromSeconds(_data.Clip.Length) : TimeSpan.Zero;
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan total) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value > total ? total : value;

    private static string Format(TimeSpan time) =>
        time.TotalHours >= 1
            ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : time.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Stop();
            _timer.Stop();
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>
    /// Waveform canvas. The static bars are cached in a bitmap and only the playhead and the metadata
    /// overlay are repainted, so a 30 ms playhead tick does not redraw thousands of lines.
    /// </summary>
    private sealed class WaveformPanel : Control
    {
        private float[] _peaks = [];
        private double _position;
        private string? _infoText;
        private Bitmap? _cache;
        private float[]? _cachedPeaks;
        private Size _cachedSize;

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public float[] Peaks
        {
            get => _peaks;
            set
            {
                _peaks = value ?? [];
                _cachedPeaks = null;
                InvalidateCache();
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string? InfoText
        {
            get => _infoText;
            set
            {
                if (string.Equals(_infoText, value, StringComparison.Ordinal)) return;
                _infoText = value;
                Invalidate();
            }
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public double Position
        {
            get => _position;
            set
            {
                var clamped = Math.Clamp(value, 0, 1);
                if (Math.Abs(clamped - _position) < 0.0002) return;
                _position = clamped;
                // Repaint the whole panel. A partial Invalidate(rectangle) is only a dirty hint:
                // Windows may clip or merge it, so the previous playhead pixel can survive and a
                // fast drag would leave a trail of red lines. Painting is already cheap because
                // the bars come from the cached bitmap.
                Invalidate();
            }
        }

        public WaveformPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = SystemColors.Window;
        }

        private void InvalidateCache()
        {
            _cache?.Dispose();
            _cache = null;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_peaks.Length == 0)
            {
                e.Graphics.Clear(BackColor);
                using var empty = new SolidBrush(SystemColors.GrayText);
                e.Graphics.DrawString(AppI18n.T("app.audio.noWaveform"), Font, empty,
                    new PointF(12, Math.Max(2, Height / 2f - Font.Height / 2f)));
            }
            else
            {
                var cache = EnsureCache();
                if (cache is not null) e.Graphics.DrawImageUnscaled(cache, 0, 0);

                var playheadX = (float)(_position * Math.Max(0, Width - 1));
                using var playhead = new Pen(Color.FromArgb(225, 70, 60), 1.5f);
                e.Graphics.DrawLine(playhead, playheadX, 0, playheadX, Height);
            }

            // Black metadata over the white/blue surface; a translucent white shadow keeps it legible
            // on top of the blue bars without a background panel hiding the waveform.
            PreviewInfoOverlay.Draw(e.Graphics, _infoText, Width, Height,
                Color.Black, Color.FromArgb(150, 255, 255, 255));
        }

        private Bitmap? EnsureCache()
        {
            if (Width <= 0 || Height <= 0) return null;
            if (_cache is not null && ReferenceEquals(_cachedPeaks, _peaks) && _cachedSize == Size)
                return _cache;

            var bitmap = new Bitmap(Width, Height);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(BackColor);
                DrawBars(g);
            }

            _cache?.Dispose();
            _cache = bitmap;
            _cachedPeaks = _peaks;
            _cachedSize = Size;
            return _cache;
        }

        private void DrawBars(Graphics g)
        {
            var count = _peaks.Length / 2;
            var max = 0.05f;
            for (var i = 0; i < _peaks.Length; i++) max = Math.Max(max, Math.Abs(_peaks[i]));
            var scale = 1f / max;
            var mid = Height / 2f;
            var width = Math.Max(1, Width);
            using var pen = new Pen(Color.FromArgb(55, 120, 185));
            for (var x = 0; x < width; x++)
            {
                var bucket = (int)((long)x * count / width);
                var min = Math.Clamp(_peaks[bucket * 2] * scale, -1, 1);
                var peak = Math.Clamp(_peaks[bucket * 2 + 1] * scale, -1, 1);
                var top = mid - peak * (Height - 4) / 2;
                var bottom = mid - min * (Height - 4) / 2;
                if (bottom - top < 1) bottom = top + 1;
                g.DrawLine(pen, x, top, x, bottom);
            }

            using var axis = new Pen(SystemColors.ControlDark);
            g.DrawLine(axis, 0, mid, width, mid);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            InvalidateCache();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _cache?.Dispose();
            base.Dispose(disposing);
        }
    }
}
