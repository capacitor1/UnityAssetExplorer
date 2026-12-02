using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using UnityAssetExplorer.Core.Assets.Font;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// Font preview with an editable sample and size/style controls. Embedded TTF/OTF programs are
/// loaded into a private collection and a GDI memory resource so the input box itself uses the
/// font; custom bitmap fonts are drawn by slicing their atlas with the serialized glyph rectangles.
/// </summary>
internal sealed class FontSampleView : UserControl
{
    private const float EmbeddedDefaultSize = 36f;


    private readonly Label _title;
    private readonly Label _details;
    private readonly FlowLayoutPanel _toolbar;
    private readonly Button _smaller;
    private readonly Button _larger;
    private readonly Button _reset;
    private readonly Label _sizeLabel;
    private readonly CheckBox _bold;
    private readonly CheckBox _italic;
    private readonly CheckBox _underline;
    private readonly Button _background;
    private readonly TextBox _input;
    private readonly Panel _canvas;
    private readonly ToolTip _tooltip = new();
    private readonly Font _titleFont;
    private readonly Font _boldFont;
    private readonly Font _italicFont;
    private readonly Font _underlineFont;

    private PrivateFontCollection? _collection;
    private IntPtr _memory;
    private FontFamily? _family;
    private Bitmap? _atlas;
    private FontGlyph[] _glyphs = [];
    private Dictionary<uint, FontGlyph>? _glyphMap;
    private int _atlasWidth;
    private int _atlasHeight;
    private float _lineTop;
    private float _nativeHeight = 32f;
    private float _size = EmbeddedDefaultSize;
    private FontStyle _style;
    private bool _bitmap;
    private string? _infoText;
    private string? _error;

    public FontSampleView()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = SystemColors.Window;
        ForeColor = SystemColors.WindowText;
        var uiFont = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        Font = uiFont;

        _titleFont = new Font(uiFont, FontStyle.Bold);
        _boldFont = new Font(uiFont, FontStyle.Bold);
        _italicFont = new Font(uiFont, FontStyle.Italic);
        _underlineFont = new Font(uiFont, FontStyle.Underline);

        _title = new Label
        {
            AutoSize = true,
            Font = _titleFont,
            Text = AppI18n.T("app.font.title"),
            Margin = new Padding(0, 0, 12, 0),
        };
        _details = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.GrayText,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Text = string.Empty,
        };
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.Controls.Add(_title, 0, 0);
        header.Controls.Add(_details, 1, 0);

        _smaller = MakeButton("A-");
        _larger = MakeButton("A+");
        _background = MakeButton(AppI18n.T("app.font.background"));
        _reset = MakeButton(AppI18n.T("common.reset"));
        _sizeLabel = new Label
        {
            AutoSize = false,
            Width = 66,
            Height = 28,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0, 0, 4, 0),
            Text = "36 pt",
        };
        _bold = MakeStyleButton("B", _boldFont);
        _italic = MakeStyleButton("I", _italicFont);
        _underline = MakeStyleButton("U", _underlineFont);
        _toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 4, 0, 4),
        };
        _toolbar.Controls.AddRange([_smaller, _sizeLabel, _larger, _bold, _italic, _underline, _background, _reset]);

        _input = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            AcceptsReturn = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            MaxLength = 0,
            HideSelection = false,
            Margin = new Padding(0),
            Font = uiFont,
        };
        var inputRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 4),
        };
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputRow.Controls.Add(new Label
        {
            AutoSize = true,
            Text = AppI18n.T("app.font.sampleLabel"),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 8, 0),
            Anchor = AnchorStyles.Left,
        }, 0, 0);
        inputRow.Controls.Add(_input, 1, 0);

        _canvas = new BufferedPanel
        {
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Window,
            BorderStyle = BorderStyle.FixedSingle,
            TabStop = false,
        };
        _canvas.Paint += OnCanvasPaint;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(8),
            BackColor = SystemColors.Window,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(_toolbar, 0, 1);
        layout.Controls.Add(inputRow, 0, 2);
        layout.Controls.Add(_canvas, 0, 3);
        Controls.Add(layout);

        _smaller.Click += (_, _) => ChangeSize(-(_bitmap ? 4f : 2f));
        _larger.Click += (_, _) => ChangeSize(_bitmap ? 4f : 2f);
        _bold.CheckedChanged += (_, _) => UpdateStyle();
        _italic.CheckedChanged += (_, _) => UpdateStyle();
        _underline.CheckedChanged += (_, _) => UpdateStyle();
        _background.Click += (_, _) => ChooseBackground();
        _reset.Click += (_, _) => ResetPreview();
        _input.TextChanged += (_, _) => _canvas.Invalidate();

        _tooltip.SetToolTip(_smaller, AppI18n.T("app.font.smaller"));
        _tooltip.SetToolTip(_larger, AppI18n.T("app.font.larger"));
        _tooltip.SetToolTip(_bold, AppI18n.T("app.font.bold"));
        _tooltip.SetToolTip(_italic, AppI18n.T("app.font.italic"));
        _tooltip.SetToolTip(_underline, AppI18n.T("app.font.underline"));
        _tooltip.SetToolTip(_background, AppI18n.T("app.font.backgroundTip"));
        _tooltip.SetToolTip(_reset, AppI18n.T("app.font.resetTip"));
        _tooltip.SetToolTip(_input, AppI18n.T("app.font.inputTip"));
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? InfoText
    {
        get => _infoText;
        set
        {
            _infoText = value;
            _details.Text = value?.Replace("\r", " ").Replace("\n", " · ", StringComparison.Ordinal) ?? string.Empty;
        }
    }

    private static Button MakeButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Margin = new Padding(0, 0, 4, 0),
        UseVisualStyleBackColor = true,
    };

    private static CheckBox MakeStyleButton(string text, Font font) => new()
    {
        Text = text,
        Font = font,
        Appearance = Appearance.Button,
        AutoSize = true,
        TextAlign = ContentAlignment.MiddleCenter,
        Margin = new Padding(0, 0, 4, 0),
        UseVisualStyleBackColor = true,
    };

    public void SetFont(FontPreviewData font)
    {
        ArgumentNullException.ThrowIfNull(font);
        ReleaseFont();
        _title.Text = AppI18n.T("app.font.titleWithName", font.Name);
        _error = null;
        try
        {
            if (font.IsBitmap)
            {
                _bitmap = true;
                _glyphs = [.. font.Glyphs];
                _glyphMap = new Dictionary<uint, FontGlyph>(_glyphs.Length);
                foreach (var glyph in _glyphs) _glyphMap[glyph.Index] = glyph;
                var atlas = font.Atlas ?? throw new InvalidDataException(AppI18n.T("app.font.atlasMissing"));
                _atlasWidth = atlas.Width;
                _atlasHeight = atlas.Height;
                // BitmapFactory converts RGBA to BGRA in place; clone because the preview owns the array.
                _atlas = BitmapFactory.FromRgba((byte[])atlas.Rgba.Clone(), atlas.Width, atlas.Height);
                UpdateGlyphMetrics();
                _size = Math.Max(8f, _nativeHeight);
                _bold.Enabled = _italic.Enabled = _underline.Enabled = false;
                _input.Text = BuildGlyphSample();
            }
            else
            {
                _bitmap = false;
                var length = font.ByteLength;
                _memory = Marshal.AllocCoTaskMem(length);
                using (var target = new FontMemoryStream(_memory, length)) font.CopyTo(target);
                _collection = new PrivateFontCollection();
                _collection.AddMemoryFont(_memory, length);
                _family = _collection.Families.FirstOrDefault()
                    ?? throw new InvalidDataException(AppI18n.T("app.font.noFamily"));
                _size = EmbeddedDefaultSize;
                _bold.Enabled = _italic.Enabled = _underline.Enabled = true;
                _bold.Checked = false;
                _italic.Checked = false;
                _underline.Checked = false;
                _style = FontStyle.Regular;
                _input.Text = AppI18n.T("app.font.sampleText");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or
                                       EndOfStreamException or OverflowException)
        {
            // One unreadable font must not take down the preview; draw the reason instead.
            ReleaseFont();
            _title.Text = AppI18n.T("app.font.titleWithName", font.Name);
            _error = ex.Message;
        }

        UpdateSizeLabel();
        _canvas.Invalidate();
    }

    public void Clear()
    {
        ReleaseFont();
        _title.Text = AppI18n.T("app.font.title");
        _details.Text = string.Empty;
        _input.Text = string.Empty;
        _error = null;
        _size = EmbeddedDefaultSize;
        UpdateSizeLabel();
        _canvas.Invalidate();
    }

    private void ReleaseFont()
    {
        _family = null;
        _collection?.Dispose();
        _collection = null;
        if (_memory != IntPtr.Zero)
        {
            Marshal.FreeCoTaskMem(_memory);
            _memory = IntPtr.Zero;
        }
        _atlas?.Dispose();
        _atlas = null;
        _atlasWidth = 0;
        _atlasHeight = 0;
        _glyphs = [];
        _glyphMap = null;
        _bitmap = false;
        _error = null;
    }

    private void UpdateStyle()
    {
        var style = FontStyle.Regular;
        if (_bold.Checked) style |= FontStyle.Bold;
        if (_italic.Checked) style |= FontStyle.Italic;
        if (_underline.Checked) style |= FontStyle.Underline;
        _style = style;
        _canvas.Invalidate();
    }

    private void ChangeSize(float delta)
    {
        _size = Math.Clamp(_size + delta, 4f, 512f);
        UpdateSizeLabel();
        _canvas.Invalidate();
    }

    private void ChooseBackground()
    {
        using var dialog = new ColorDialog
        {
            Color = _canvas.BackColor,
            FullOpen = true,
            AnyColor = true,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _canvas.BackColor = dialog.Color;
            _canvas.Invalidate();
        }
    }

    private void ResetPreview()
    {
        _size = _bitmap ? Math.Max(8f, _nativeHeight) : EmbeddedDefaultSize;
        _bold.Checked = false;
        _italic.Checked = false;
        _underline.Checked = false;
        _style = FontStyle.Regular;
        _input.Text = _bitmap ? BuildGlyphSample() : AppI18n.T("app.font.sampleText");
        UpdateSizeLabel();
        _canvas.Invalidate();
    }

    private void UpdateSizeLabel()
    {
        _sizeLabel.Text = _bitmap
            ? string.Create(CultureInfo.InvariantCulture, $"{_size:0} px")
            : string.Create(CultureInfo.InvariantCulture, $"{_size:0} pt");
    }

    private void UpdateGlyphMetrics()
    {
        var minY = float.MaxValue;
        var maxBottom = float.MinValue;
        foreach (var glyph in _glyphs)
        {
            var height = Math.Abs(glyph.VertHeight);
            if (height <= 0) height = glyph.UvHeight * _atlasHeight;
            minY = Math.Min(minY, glyph.VertY);
            maxBottom = Math.Max(maxBottom, glyph.VertY + height);
        }
        _lineTop = _glyphs.Length == 0 ? 0 : minY;
        _nativeHeight = _glyphs.Length == 0 ? 32f : Math.Max(1f, maxBottom - minY);
    }

    private string BuildGlyphSample()
    {
        var builder = new StringBuilder();
        foreach (var glyph in _glyphs)
        {
            if (glyph.Index > 0x10FFFF || !Rune.IsValid((int)glyph.Index)) continue;
            builder.Append(char.ConvertFromUtf32((int)glyph.Index));
            if (builder.Length >= 64) break;
        }
        return builder.Length == 0 ? "0123456789" : builder.ToString();
    }

    private void OnCanvasPaint(object? sender, PaintEventArgs e)
    {
        var graphics = e.Graphics;
        graphics.Clear(_canvas.BackColor);
        if (_error is not null)
        {
            using var errorFont = new Font(SystemFonts.DefaultFont, FontStyle.Bold);
            graphics.DrawString(_error, errorFont, Brushes.Firebrick, new PointF(12, 12));
            return;
        }
        if (_bitmap) DrawBitmapText(graphics);
        else DrawEmbeddedText(graphics);
    }

    private void DrawEmbeddedText(Graphics graphics)
    {
        if (_family is null || _input.TextLength == 0) return;
        using var font = new Font(_family, _size, _style, GraphicsUnit.Point);
        var bounds = new RectangleF(12, 12,
            Math.Max(1f, _canvas.ClientSize.Width - 24f),
            Math.Max(1f, _canvas.ClientSize.Height - 24f));
        using var format = new StringFormat(StringFormatFlags.LineLimit) { Trimming = StringTrimming.None };
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString(_input.Text, font, SystemBrushes.WindowText, bounds, format);
    }

    private void DrawBitmapText(Graphics graphics)
    {
        if (_atlas is null || _glyphMap is null || _input.TextLength == 0) return;
        graphics.InterpolationMode = _size >= _nativeHeight
            ? InterpolationMode.NearestNeighbor
            : InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.SmoothingMode = SmoothingMode.None;

        var scale = _size / Math.Max(1f, _nativeHeight);
        var left = 12f;
        var right = Math.Max(left + 1f, _canvas.ClientSize.Width - 12f);
        var lineHeight = Math.Max(1f, _nativeHeight) * scale;
        var penX = left;
        var lineTop = 12f;
        foreach (var rune in _input.Text.EnumerateRunes())
        {
            if (rune.Value == '\r') continue;
            if (rune.Value == '\n')
            {
                penX = left;
                lineTop += lineHeight + 4f;
                continue;
            }
            if (!_glyphMap.TryGetValue((uint)rune.Value, out var glyph))
            {
                penX += _size * 0.5f;
                if (penX > right) { penX = left; lineTop += lineHeight + 4f; }
                continue;
            }

            var advance = Math.Max(1f, glyph.Advance) * scale;
            if (penX > left && penX + advance > right)
            {
                penX = left;
                lineTop += lineHeight + 4f;
            }

            var destinationWidth = Math.Abs(glyph.VertWidth) * scale;
            var destinationHeight = Math.Abs(glyph.VertHeight) * scale;
            if (destinationWidth <= 0) destinationWidth = glyph.UvWidth * _atlasWidth * scale;
            if (destinationHeight <= 0) destinationHeight = glyph.UvHeight * _atlasHeight * scale;
            var sourceX = glyph.UvX * _atlasWidth;
            var sourceY = (1f - glyph.UvY - glyph.UvHeight) * _atlasHeight;
            var sourceWidth = glyph.UvWidth * _atlasWidth;
            var sourceHeight = glyph.UvHeight * _atlasHeight;
            sourceX = Math.Clamp(sourceX, 0f, _atlasWidth);
            sourceY = Math.Clamp(sourceY, 0f, _atlasHeight);
            sourceWidth = Math.Clamp(sourceWidth, 0f, _atlasWidth - sourceX);
            sourceHeight = Math.Clamp(sourceHeight, 0f, _atlasHeight - sourceY);
            if (sourceWidth > 0 && sourceHeight > 0 && destinationWidth > 0 && destinationHeight > 0)
            {
                var destinationX = penX + glyph.VertX * scale;
                var destinationY = lineTop + (glyph.VertY - _lineTop) * scale;
                graphics.DrawImage(_atlas,
                    new RectangleF(destinationX, destinationY, destinationWidth, destinationHeight),
                    new RectangleF(sourceX, sourceY, sourceWidth, sourceHeight), GraphicsUnit.Pixel);
            }
            penX += advance;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseFont();
            _tooltip.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _titleFont.Dispose();
            _boldFont.Dispose();
            _italicFont.Dispose();
            _underlineFont.Dispose();
        }
    }

    /// <summary>Double-buffered canvas for the large sample; the base Panel does not expose the style.</summary>
    private sealed class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }
    }

    /// <summary>
    /// Write-only view over an unmanaged block, so the font bytes are streamed straight into the
    /// memory the <see cref="PrivateFontCollection"/> and GDI keep referencing.
    /// </summary>
    private sealed class FontMemoryStream : Stream
    {
        private readonly nint _start;
        private readonly long _length;
        private long _position;

        public FontMemoryStream(nint start, long length)
        {
            _start = start;
            _length = length;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_position > _length - buffer.Length)
            {
                throw new EndOfStreamException(AppI18n.T("app.font.payloadBlock"));
            }

            Marshal.Copy(buffer.ToArray(), 0, _start + checked((int)_position), buffer.Length);
            _position += buffer.Length;
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
