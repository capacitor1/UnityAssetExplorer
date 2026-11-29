using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Games.Arknights.Compression;

/// <summary>
/// Arknights stores data blocks with compression codes 4 and 5, both using the private LZ4 layout
/// from AnimeStudio's <c>LZ4Ak</c>. The codec keeps its two block buffers between calls, so one
/// container open reuses them instead of allocating per block; instances are not thread-safe.
/// </summary>
internal sealed class ArknightsLz4BlockCodec : IBundlePrivateBlockCodec
{
    private const uint SwapCode4 = 4;
    private const uint SwapCode5 = 5;

    private byte[]? _compressed;
    private byte[]? _decoded;

    public string Name => "enc.arknights.lz4";

    public bool Owns(uint compressionCode) => compressionCode is SwapCode4 or SwapCode5;

    public void Decode(uint compressionCode, IRandomAccessSource input, Stream output, long decodedLength,
        CancellationToken cancellationToken = default)
    {
        if (input.Length > Array.MaxLength || decodedLength > Array.MaxLength)
        {
            ArknightsLz4Decoder.Decompress(input, output, decodedLength, cancellationToken);
            return;
        }

        var compressedLength = (int)input.Length;
        var decodedCapacity = (int)decodedLength;
        var compressedBuffer = _compressed;
        if (compressedBuffer is null || compressedBuffer.Length < compressedLength)
        {
            compressedBuffer = new byte[compressedLength];
            _compressed = compressedBuffer;
        }

        var decodedBuffer = _decoded;
        if (decodedBuffer is null || decodedBuffer.Length < decodedCapacity)
        {
            decodedBuffer = new byte[decodedCapacity];
            _decoded = decodedBuffer;
        }

        var compressed = compressedBuffer.AsSpan(0, compressedLength);
        var decoded = decodedBuffer.AsSpan(0, decodedCapacity);
        input.ReadExactly(0, compressed);
        var written = ArknightsLz4Decoder.Decompress(compressed, decoded);
        if (written != decodedCapacity)
            throw new InvalidDataException(
                $"Arknights LZ4 block wrote {written} bytes, expected {decodedCapacity}.");
        cancellationToken.ThrowIfCancellationRequested();
        output.Write(decoded);
    }
}
