using Microsoft.Win32.SafeHandles;

namespace UnityAssetExplorer.Core.IO;

/// <summary>
/// Read-only file source backed by a native file handle and <see cref="RandomAccess"/>.
/// </summary>
public sealed class FileSource : IRandomAccessSource
{
    private readonly SafeFileHandle _handle;
    private readonly long _length;

    private FileSource(string fullPath, SafeFileHandle handle, long length)
    {
        Name = fullPath;
        _handle = handle;
        _length = length;
    }

    public string Name { get; }

    public long Length => _length;

    public static FileSource Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var fullPath = Path.GetFullPath(path);
        var handle = File.OpenHandle(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            FileOptions.Asynchronous | FileOptions.RandomAccess);

        try
        {
            var length = RandomAccess.GetLength(handle);
            return new FileSource(fullPath, handle, length);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public int Read(long offset, Span<byte> destination)
    {
        SourceGuard.ValidateRead(offset, destination.Length, _length);
        return destination.IsEmpty ? 0 : RandomAccess.Read(_handle, destination, offset);
    }

    public ValueTask<int> ReadAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        SourceGuard.ValidateRead(offset, destination.Length, _length);
        return destination.IsEmpty
            ? ValueTask.FromResult(0)
            : RandomAccess.ReadAsync(_handle, destination, offset, cancellationToken);
    }

    public IRandomAccessSource Slice(long offset, long length, string? name = null)
        => new SourceSlice(this, offset, length, name);

    public void Dispose() => _handle.Dispose();
}
