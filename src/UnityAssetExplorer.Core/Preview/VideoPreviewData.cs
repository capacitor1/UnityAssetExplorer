using UnityAssetExplorer.Core.Assets.VideoClip;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>Physical MP4 extracted into this cache session for MediaFoundation/WPF playback.</summary>
public sealed class VideoPreviewData : IDisposable
{
    private TempCacheFile? _file;
    private bool _disposed;

    public VideoPreviewData(VideoClipView clip, TempCacheFile file)
    {
        Clip = clip;
        _file = file;
    }

    public VideoClipView Clip { get; }
    public string Path => _file?.Path ?? throw new ObjectDisposedException(nameof(VideoPreviewData));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _file?.Dispose();
        _file = null;
    }
}
