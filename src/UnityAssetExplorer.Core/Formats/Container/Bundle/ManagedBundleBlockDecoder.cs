using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Formats.Container.Bundle;

/// <summary>Reusable managed decode path; buffered ordinary blocks and streaming CLR-large blocks.</summary>
public static class ManagedBundleBlockDecoder
{
    public static void Decode(BundleCompression compression, IRandomAccessSource input, Stream output,
        long decodedLength, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input); ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(decodedLength); cancellationToken.ThrowIfCancellationRequested();
        if (compression == BundleCompression.None)
        {
            if (input.Length != decodedLength) throw new InvalidDataException("Uncompressed block sizes differ.");
            input.CopyTo(output, cancellationToken); return;
        }
        if (compression is BundleCompression.Lz4 or BundleCompression.Lz4Hc)
        {
            if (input.Length <= Array.MaxLength && decodedLength <= Array.MaxLength)
            {
                var compressed = new byte[(int)input.Length]; var decoded = new byte[(int)decodedLength];
                input.ReadExactly(0, compressed);
                var written = Lz4BlockDecoder.Decompress(compressed, decoded);
                if (written != decodedLength) throw new InvalidDataException("LZ4 block output length differs from its declaration.");
                cancellationToken.ThrowIfCancellationRequested(); output.Write(decoded);
            }
            else Lz4StreamDecoder.Decompress(input, output, decodedLength, cancellationToken);
            return;
        }
        if (compression == BundleCompression.Lzma)
        { LzmaBlockDecoder.Decompress(input, decodedLength, output, cancellationToken); return; }
        if (compression == BundleCompression.Zstd)
        { ZstdBlockDecoder.Decompress(input, decodedLength, output, cancellationToken); return; }
        throw new NotSupportedException($"No managed decoder is registered for {compression}.");
    }
}
