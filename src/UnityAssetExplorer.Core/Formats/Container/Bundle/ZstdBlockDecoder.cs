using ZstdSharp;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>
/// Unity Zstd block decoder (standard zstd frames).
/// </summary>
/// <remarks>
/// Unverified: no local sample uses Zstd block compression yet. The Unity enum value 5 collides
/// with private LZ4 variants used by some games, so the mapping must be overridden by a plugin
/// capability before relying on it. Implemented so the standard path is ready when a sample
/// appears; verify output size and bytes before trusting it.
/// </remarks>
public static class ZstdBlockDecoder
{
    /// <summary>Decodes a block into a caller-provided buffer.</summary>
    public static int Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var compressed = source.ToArray();
        using var input = new MemoryStream(compressed, writable: false);
        var output = new byte[destination.Length];
        using (var sink = new MemoryStream(output))
        {
            DecompressCore(input, destination.Length, sink, default, default);
        }

        output.CopyTo(destination);
        return output.Length;
    }

    /// <summary>Decodes a block straight into <paramref name="destination"/>.</summary>
    public static void Decompress(byte[] source, int length, long uncompressedSize, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        using var input = new MemoryStream(source, 0, length, writable: false);
        DecompressCore(input, uncompressedSize, destination, default, default);
    }

    /// <summary>Streams a source slice without a compressed-block array.</summary>
    public static void Decompress(IRandomAccessSource source, long uncompressedSize, Stream destination,
        CancellationToken cancellationToken = default)
    {
        using var input = new SourceReadStream(source, cancellationToken);
        DecompressCore(input, uncompressedSize, destination, default, cancellationToken);
    }

    /// <summary>
    /// Streams one zstd frame whose matches may reference a preset dictionary. The dictionary is
    /// history only and is never written to the destination.
    /// </summary>
    public static void Decompress(IRandomAccessSource source, long uncompressedSize, Stream destination,
        ReadOnlySpan<byte> dictionary, CancellationToken cancellationToken = default)
    {
        using var input = new SourceReadStream(source, cancellationToken);
        DecompressCore(input, uncompressedSize, destination, dictionary, cancellationToken);
    }

    private static void DecompressCore(Stream input, long uncompressedSize, Stream destination,
        ReadOnlySpan<byte> dictionary, CancellationToken cancellationToken = default)
    {
        using var decompressor = new Decompressor();
        if (!dictionary.IsEmpty) decompressor.LoadDictionary(dictionary);
        using var stream = new DecompressionStream(input, decompressor, 1 << 16,
            checkEndOfStream: true, preserveDecompressor: true, leaveOpen: true);
        var buffer = new byte[1 << 16];
        var written = 0L;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (read > uncompressedSize - written)
            {
                throw new InvalidDataException(
                    $"Zstd block writes more than the declared {uncompressedSize} bytes.");
            }

            destination.Write(buffer, 0, read);
            written += read;
        }

        if (written != uncompressedSize)
        {
            throw new InvalidDataException($"Zstd block wrote {written} bytes, expected {uncompressedSize}.");
        }
    }
}


