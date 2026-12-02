using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// One depth slice of a volume plus a slice slider. The slider is the volume equivalent of the
/// AudioClip seek bar: dragging it walks the depth axis, and the numeric box beside it allows exact
/// entry while always showing the current slice. Dragging quickly gives a flip-book comparison.
/// </summary>
internal sealed class VolumeViewer : UserControl
{
    /// <summary>TrackBar's documented maximum; deeper volumes are scaled onto the full range.</summary>
    private const int SliderLimit = 32767;

    private readonly ImageViewer _image = new() { Dock = DockStyle.Fill };
    private readonly TrackBar _slice = new()
    {
        Minimum = 0,
        Maximum = 0,
        TickStyle = TickStyle.None,
        Dock = DockStyle.Fill,
    };
    private readonly NumericUpDown _index = new()
    {
        Minimum = 1,
        Maximum = 1,
        Width = 78,
        TextAlign = HorizontalAlignment.Right,
        Visible = false,
    };
    private readonly Label _count = new() { AutoSize = true, Padding = new(4, 6, 8, 0) };
    private IPreviewVolumeSource? _source;
    private int _depth = 1;
    private int _sliderMaximum;
    private bool _syncing;

    public VolumeViewer()
    {
        BackColor = SystemColors.Control;
        _slice.ValueChanged += (_, _) => OnTrackChanged();
        _slice.Scroll += (_, _) => OnTrackChanged();
        _index.ValueChanged += (_, _) => OnIndexChanged();
        _index.KeyUp += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Tab) OnIndexChanged();
        };
        _image.ReadFailed += ex => ReadFailed?.Invoke(ex);

        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 34,
            ColumnCount = 3,
            RowCount = 1,
            Padding = new(8, 3, 8, 3),
        };
        bottom.ColumnStyles.Add(new(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new(SizeType.AutoSize));
        bottom.ColumnStyles.Add(new(SizeType.AutoSize));
        bottom.Controls.Add(_slice, 0, 0);
        bottom.Controls.Add(_index, 1, 0);
        bottom.Controls.Add(_count, 2, 0);

        Controls.Add(_image);
        Controls.Add(bottom);
    }

    public event Action<Exception>? ReadFailed;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? InfoText
    {
        get => _image.InfoText;
        set => _image.InfoText = value;
    }

    public Task WhenIdleAsync() => _image.WhenIdleAsync();

    public void Clear()
    {
        _source = null;
        _depth = 1;
        _sliderMaximum = 0;
        _image.SetSource(null);
        _syncing = true;
        try
        {
            _slice.Maximum = 0;
            _slice.Value = 0;
            _index.Maximum = 1;
            _index.Value = 1;
        }
        finally
        {
            _syncing = false;
        }

        _index.Visible = false;
        _count.Text = string.Empty;
    }

    /// <summary>The source is borrowed; its owner keeps the session alive until reads drain.</summary>
    public void SetVolume(IPreviewVolumeSource source, string? infoText = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
        _depth = Math.Max(1, source.Depth);
        // One slider step per depth slice whenever the depth fits the native control; deeper volumes
        // share a step, and the numeric box still addresses every slice directly.
        _sliderMaximum = Math.Min(_depth - 1, SliderLimit);
        _syncing = true;
        try
        {
            _slice.Maximum = _sliderMaximum;
            _slice.Value = 0;
            _slice.SmallChange = 1;
            _slice.LargeChange = Math.Max(1, _sliderMaximum / 50);
            // Ticks land exactly on slices only while the ruler stays readable; a deep volume drops
            // the ruler instead of painting the bar solid.
            _slice.TickFrequency = _depth is > 1 and <= 33
                ? 1
                : Math.Max(1, _sliderMaximum / 64);
            _slice.TickStyle = _depth is > 1 and <= 33 ? TickStyle.BottomRight : TickStyle.None;
            _index.Maximum = _depth;
            _index.Value = 1;
            _index.Visible = true;
            _count.Text = AppI18n.T("app.texture3d.sliceCount", _depth);
        }
        finally
        {
            _syncing = false;
        }

        source.Slice = 0;
        _image.InfoText = infoText;
        _image.SetSource(source);
    }

    private void OnTrackChanged()
    {
        if (_syncing || _source is null) return;
        Apply(SliceFromSlider(_slice.Value));
    }

    private void OnIndexChanged()
    {
        if (_syncing || _source is null) return;
        // The box is 1-based for readers; the source cursor stays 0-based.
        Apply((int)_index.Value - 1);
    }

    private int SliceFromSlider(int value)
    {
        if (_sliderMaximum <= 0 || _depth <= 1) return 0;
        var scaled = value / (double)_sliderMaximum * (_depth - 1);
        return Math.Clamp((int)Math.Round(scaled), 0, _depth - 1);
    }

    private int SliderFromSlice(int slice)
    {
        if (_sliderMaximum <= 0 || _depth <= 1) return 0;
        var scaled = slice / (double)(_depth - 1) * _sliderMaximum;
        return Math.Clamp((int)Math.Round(scaled), 0, _sliderMaximum);
    }

    /// <summary>
    /// Moves the slice cursor and re-reads pixels. The visible rectangle is re-requested because the
    /// source changed under it; zoom, pan and channel toggles are preserved.
    /// </summary>
    private void Apply(int slice)
    {
        var source = _source;
        if (source is null) return;
        var clamped = Math.Clamp(slice, 0, _depth - 1);
        if (source.Slice == clamped) return;
        source.Slice = clamped;
        _syncing = true;
        try
        {
            var slider = SliderFromSlice(clamped);
            if (_slice.Value != slider) _slice.Value = slider;
            var shown = (decimal)(clamped + 1);
            if (_index.Value != shown) _index.Value = shown;
        }
        finally
        {
            _syncing = false;
        }

        _image.RefreshSource();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _source = null;
        base.Dispose(disposing);
    }
}
