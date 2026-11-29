using System.Buffers;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.UnityFsFakeHeader;

/// <summary>
/// Streams a source and returns the offset of the first <c>UnityFS</c> signature. Only the six
/// bytes needed to recognize a signature split across read buffers are carried over, so the file
/// is never materialized and the scan stops at the first match.
/// </summary>
internal static class UnityFsSignatureScan
{
    private const int BufferSize = 64 << 10;

    public static bool TryFindFirst(IRandomAccessSource source, out long offset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ReadOnlySpan<byte> signature = "UnityFS"u8;

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long position = 0;
            var carry = 0;
            while (position < source.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length - carry, source.Length - position);
                source.ReadExactly(position, buffer.AsSpan(carry, count));
                var window = buffer.AsSpan(0, carry + count);
                var index = window.IndexOf(signature);
                if (index >= 0)
                {
                    offset = position - carry + index;
                    return true;
                }

                position += count;
                carry = Math.Min(signature.Length - 1, window.Length);
                window[^carry..].CopyTo(buffer);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        offset = -1;
        return false;
    }
}
