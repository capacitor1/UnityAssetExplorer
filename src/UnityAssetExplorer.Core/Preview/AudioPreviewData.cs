using UnityAssetExplorer.Core.Assets.AudioClip;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>
/// Decoded preview WAV backed by a pinned session VFS extent. The cache entry outlives individual
/// previews so a second look at the same clip does not decode again; it is removed with the session
/// directory, not when this lease closes. The host opens a seekable cursor over the extent.
/// </summary>
public sealed class AudioPreviewData : IDisposable
{
    private IRandomAccessSource? _wavSource;
    private bool _disposed;

    public AudioPreviewData(AudioClipInfo clip, IRandomAccessSource wavSource, AudioDecodedInfo? decoded = null)
    {
        ArgumentNullException.ThrowIfNull(wavSource);
        Clip = clip;
        _wavSource = wavSource;
        Decoded = decoded;
    }

    public AudioClipInfo Clip { get; }

    /// <summary>Wave format produced by the decode, when the caller has it.</summary>
    public AudioDecodedInfo? Decoded { get; }

    public long WavLength => (_wavSource ?? throw new ObjectDisposedException(nameof(AudioPreviewData))).Length;

    /// <summary>Opens a non-owning seekable stream over the cached WAV extent.</summary>
    public Stream OpenWavStream()
        => new SourceReadStream(_wavSource ?? throw new ObjectDisposedException(nameof(AudioPreviewData)));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // The cache entry is pinned by the session, so only this reader lease is released.
        _wavSource?.Dispose();
        _wavSource = null;
    }
}
