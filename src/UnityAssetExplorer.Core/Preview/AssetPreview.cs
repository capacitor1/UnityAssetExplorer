using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Preview;

public enum AssetPreviewKind { Text, Image, Font, Audio, Video, Model, Failure }

/// <summary>
/// One UI-neutral preview and its temporary resources. Dispose after all display reads have
/// finished. Failure is diagnostic data, never exception text presented as asset content.
/// </summary>
public sealed class AssetPreview : IDisposable
{
    private IDisposable? _context;
    private TempCache? _cache;
    private bool _disposed;
    private AssetPreview(AssetPreviewKind kind, string information) { Kind = kind; Information = information; }
    public AssetPreviewKind Kind { get; }
    public string Information { get; }
    public IPreviewTextDocument? Document { get; private init; }
    public IPreviewImageSource? ImageSource { get; private init; }
    public byte[]? FontData { get; private init; }
    public FontPreviewData? Font { get; private set; }
    public string? FontName { get; private init; }
    public AudioPreviewData? Audio { get; private init; }
    public VideoPreviewData? Video { get; private init; }
    public ModelPreviewScene? Model { get; private init; }
    public Diagnostic? Failure { get; private init; }
    public static AssetPreview Text(IPreviewTextDocument document, string information)
        => new(AssetPreviewKind.Text, information) { Document = document };
    public static AssetPreview Image(IPreviewImageSource source, string information)
        => new(AssetPreviewKind.Image, information) { ImageSource = source };
    public static AssetPreview FontPreview(FontPreviewData data, string name, string information)
        => new(AssetPreviewKind.Font, information) { Font = data, FontName = name };
    public static AssetPreview AudioPreview(AudioPreviewData data, string information)
        => new(AssetPreviewKind.Audio, information) { Audio = data };
    public static AssetPreview VideoPreview(VideoPreviewData data, string information)
        => new(AssetPreviewKind.Video, information) { Video = data };
    public static AssetPreview ModelPreview(ModelPreviewScene scene, string information)
        => new(AssetPreviewKind.Model, information) { Model = scene };
    public static AssetPreview Failed(Diagnostic diagnostic)
        => new(AssetPreviewKind.Failure, diagnostic.Message) { Failure = diagnostic };
    internal void Own(TempCache cache, IDisposable context, bool ownsCache = true) { _cache = ownsCache ? cache : null; _context = context; }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            Document?.Dispose();
        }
        finally
        {
            try
            {
                Font?.Dispose();
            }
            finally
            {
                try { Model?.Dispose(); }
                finally { DisposeMedia(); }
            }
        }
    }

    private void DisposeMedia()
    {
        try
        {
            Audio?.Dispose();
        }
        finally
        {
            try
            {
                Video?.Dispose();
            }
            finally
            {
                try { _context?.Dispose(); }
                finally { _cache?.Dispose(); }
            }
        }
    }
}
