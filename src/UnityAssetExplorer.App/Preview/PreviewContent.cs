using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.App.Preview;

internal enum PreviewKind
{
    Text,
    Image,
    Font,
    Audio,
    Video,
    Model,
    Failure,
}

/// <summary>
/// One display-ready preview. It owns the image or the Core document/cache until replaced.
/// Always dispose a superseded or rejected instance.
/// </summary>
internal sealed class PreviewContent : IDisposable
{
    private bool _disposed;

    public PreviewKind Kind { get; private init; }

    public string? Info { get; private init; }

    public IPreviewTextDocument? Document { get; private init; }

    /// <summary>True when this content owns a document the Core preview does not dispose.</summary>
    public bool OwnsDocument { get; private init; }

    public AssetPreview? CorePreview { get; private init; }

    public byte[]? FontData { get; private init; }

    /// <summary>Streaming font payload; kept alive by <see cref="CorePreview"/> until converted.</summary>
    public FontPreviewData? Font { get; private init; }

    public string? FontName { get; private init; }

    public IPreviewImageSource? ImageSource { get; private init; }

    /// <summary>
    /// Set when the image is a volume: the viewer shows one depth slice and exposes a slice slider.
    /// </summary>
    public IPreviewVolumeSource? VolumeSource { get; private init; }

    public AudioPreviewData? Audio { get; private init; }

    public VideoPreviewData? Video { get; private init; }

    public ModelPreviewScene? Model { get; private init; }

    public string? FailureMessage { get; private init; }

    public static PreviewContent TextContent(IPreviewTextDocument document, string? info, AssetPreview? owner = null,
        bool ownsDocument = false) =>
        new() { Kind = PreviewKind.Text, Document = document, Info = info, CorePreview = owner, OwnsDocument = ownsDocument };

    public static PreviewContent ImageContent(IPreviewImageSource image, string? info, AssetPreview owner) =>
        new()
        {
            Kind = PreviewKind.Image, ImageSource = image, Info = info, CorePreview = owner,
            VolumeSource = image as IPreviewVolumeSource,
        };

    public static PreviewContent FontContent(FontPreviewData data, string name, string? info, AssetPreview owner) =>
        new() { Kind = PreviewKind.Font, Font = data, FontName = name, Info = info, CorePreview = owner };

    public static PreviewContent AudioContent(AudioPreviewData audio, string? info, AssetPreview owner) =>
        new() { Kind = PreviewKind.Audio, Audio = audio, Info = info, CorePreview = owner };

    public static PreviewContent VideoContent(VideoPreviewData video, string? info, AssetPreview owner) =>
        new() { Kind = PreviewKind.Video, Video = video, Info = info, CorePreview = owner };

    public static PreviewContent ModelContent(ModelPreviewScene model, string? info, AssetPreview owner) =>
        new() { Kind = PreviewKind.Model, Model = model, Info = info, CorePreview = owner };

    public static PreviewContent FailureContent(string message) => new() { Kind = PreviewKind.Failure, FailureMessage = message };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (OwnsDocument) Document?.Dispose();
        if (CorePreview is not null) CorePreview.Dispose();
        else if (!OwnsDocument) Document?.Dispose();
    }
}
