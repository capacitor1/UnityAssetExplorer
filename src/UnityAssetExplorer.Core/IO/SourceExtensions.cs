namespace UnityAssetExplorer.Core.IO;

public static class SourceExtensions
{
    /// <summary>
    /// Streams the whole source into <paramref name="output"/> with a pooled buffer. The source is
    /// never materialized as one array, so this is safe for large objects and resources.
    /// </summary>
    public static void CopyTo(this IRandomAccessSource source, Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(output);
        cancellationToken.ThrowIfCancellationRequested();

        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 16);
        try
        {
            for (long position = 0; position < source.Length;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = (int)Math.Min(buffer.Length, source.Length - position);
                source.ReadExactly(position, buffer.AsSpan(0, count));
                output.Write(buffer.AsSpan(0, count));
                position += count;
            }
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Reads exactly <paramref name="destination"/>.Length bytes or throws.</summary>
    public static void ReadExactly(this IRandomAccessSource source, long offset, Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(source);

        var total = 0;
        while (total < destination.Length)
        {
            var read = source.Read(checked(offset + total), destination[total..]);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    $"Expected {destination.Length} bytes at 0x{offset:X} from '{source.Name}', got {total}.");
            }

            if (read < 0 || read > destination.Length - total)
            {
                throw new InvalidDataException($"Source '{source.Name}' returned an invalid read length {read}.");
            }

            total += read;
        }
    }

    /// <summary>Reads exactly <paramref name="destination"/>.Length bytes or throws.</summary>
    public static async ValueTask ReadExactlyAsync(
        this IRandomAccessSource source,
        long offset,
        Memory<byte> destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var total = 0;
        while (total < destination.Length)
        {
            var read = await source.ReadAsync(checked(offset + total), destination[total..], cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException(
                    $"Expected {destination.Length} bytes at 0x{offset:X} from '{source.Name}', got {total}.");
            }

            if (read < 0 || read > destination.Length - total)
            {
                throw new InvalidDataException($"Source '{source.Name}' returned an invalid read length {read}.");
            }

            total += read;
        }
    }
}
