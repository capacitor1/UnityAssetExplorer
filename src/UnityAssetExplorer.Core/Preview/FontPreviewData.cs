using UnityAssetExplorer.Core.Assets.Font;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>
/// Font payload for the host renderer. Embedded TTF/OTF bytes are copied exactly once, straight
/// into the destination buffer the renderer allocated. Custom bitmap fonts carry their atlas
/// pixels and serialized glyph rectangles instead of a font program.
/// </summary>
public sealed class FontPreviewData : IDisposable
{
    private FontView? _view;
    private PreviewImagePixels? _atlas;
    private bool _disposed;

    public FontPreviewData(FontView view, PreviewImagePixels? atlas = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        _view = view;
        _atlas = atlas;
    }

    public string Name => (_view ?? throw new ObjectDisposedException(nameof(FontPreviewData))).Name;

    /// <summary>True when this is a custom bitmap font with an atlas instead of a font program.</summary>
    public bool IsBitmap => _atlas is not null;

    /// <summary>Atlas image for a bitmap font; null for an embedded TTF/OTF.</summary>
    public PreviewImagePixels? Atlas => _atlas;

    /// <summary>Serialized glyph rectangles; also present for embedded fonts.</summary>
    public IReadOnlyList<FontGlyph> Glyphs =>
        (_view ?? throw new ObjectDisposedException(nameof(FontPreviewData))).Glyphs;

    /// <summary>Byte length of the embedded font program.</summary>
    public long Length => (_view ?? throw new ObjectDisposedException(nameof(FontPreviewData))).DataLength;

    /// <summary>Payload length as an array index; fails when the program cannot fit an array.</summary>
    public int ByteLength => checked((int)Length);

    /// <summary>
    /// Copies the embedded font program into <paramref name="destination"/> stream; never more than
    /// <see cref="ByteLength"/> bytes are written. This is the only copy of the payload.
    /// </summary>
    public void CopyTo(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var view = _view ?? throw new ObjectDisposedException(nameof(FontPreviewData));
        if (_atlas is not null || view.DataLength == 0)
            throw new InvalidOperationException($"Font '{view.Name}' has no embedded font program.");
        new SourceSlice(view.Source, view.DataOffset, view.DataLength).CopyTo(destination, cancellationToken);
    }

    /// <summary>Convenience copy for a component that requires an array (never used by the preview path).</summary>
    public byte[] ToArray()
    {
        var data = new byte[ByteLength];
        using var target = new MemoryStream(data);
        CopyTo(target);
        return data;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view = null;
        _atlas = null;
    }
}
