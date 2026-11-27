namespace UnityAssetExplorer.Core.IO;

/// <summary>
/// A read-only, position-free data source.
/// </summary>
/// <remarks>
/// Implementations must be safe for concurrent reads. Callers pass an absolute offset for
/// every read; there is deliberately no mutable <c>Position</c> anywhere in this abstraction.
/// </remarks>
public interface IRandomAccessSource : IDisposable
{
    /// <summary>Diagnostic name, usually the logical path inside the container chain.</summary>
    string Name { get; }

    /// <summary>Length in bytes.</summary>
    long Length { get; }

    /// <summary>Reads up to <paramref name="destination"/>.Length bytes at <paramref name="offset"/>.</summary>
    /// <returns>The number of bytes actually read; zero only at end of source.</returns>
    int Read(long offset, Span<byte> destination);

    /// <summary>Asynchronous counterpart of <see cref="Read"/>.</summary>
    ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a zero-copy logical view. The returned slice does not own this source's
    /// underlying data and will not dispose it.
    /// </summary>
    IRandomAccessSource Slice(long offset, long length, string? name = null);
}
