using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>
/// Single-depth volume image. The host selects the depth slice; each read returns one mip-0 slice,
/// so a deep volume never turns into an extremely wide filmstrip bitmap.
/// </summary>
public sealed class Texture3DSliceSource : IPreviewVolumeSource
{
    private readonly Texture3DView _view;
    private int _slice;

    internal Texture3DSliceSource(Texture3DView view)
    {
        _view = view;
        Width = view.Info.Width;
        Height = view.Info.Height;
        Depth = view.Info.Depth;
    }

    public int Width { get; }

    public int Height { get; }

    public int Depth { get; }

    public int Slice
    {
        get => _slice;
        set => _slice = Math.Clamp(value, 0, Math.Max(0, Depth - 1));
    }

    public PreviewImagePixels ReadPixels(PreviewImageRequest request,
        CancellationToken cancellationToken = default)
        => _view.ReadSlicePixels(_slice, request, cancellationToken);
}
