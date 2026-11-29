using System.Buffers;
using System.Security.Cryptography;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Map;

internal static class MapHash
{
    private const int BufferSize = 1024 * 1024;

    public static byte[] HashFile(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.SequentialScan);
        return SHA256.HashData(stream);
    }

    public static byte[] HashSource(IRandomAccessSource source, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var offset = 0L;
            while (offset < source.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length, source.Length - offset);
                var read = source.Read(offset, buffer.AsSpan(0, count));
                if (read <= 0) throw new EndOfStreamException($"Source '{source.Name}' ended at {offset}.");
                hash.AppendData(buffer, 0, read);
                offset += read;
            }
            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
