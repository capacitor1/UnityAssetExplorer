using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>
/// Physical media file (video, or audio-only MP4) extracted into this cache session for WebView2
/// playback. The host only needs <see cref="Path"/>; ownership of the temp file lives here.
/// </summary>
public sealed class VideoPreviewData : IDisposable
{
    private TempCacheFile? _file;
    private bool _disposed;

    public VideoPreviewData(string name, string extension, TempCacheFile file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(file);
        Name = name;
        Extension = extension;
        _file = file;
    }

    public string Name { get; }

    public string Extension { get; }

    public string Path => _file?.Path ?? throw new ObjectDisposedException(nameof(VideoPreviewData));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _file?.Dispose();
        _file = null;
    }
}
