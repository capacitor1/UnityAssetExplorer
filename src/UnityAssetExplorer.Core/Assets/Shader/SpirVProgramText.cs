using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using AssetRipper.Disassembly.SpirV;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Shader;

internal static class SpirVProgramText
{
    internal static string Convert(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (payload.Length < 4) throw new InvalidDataException("Truncated SPIR-V program.");
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(payload.Span);
        if (magic is SmolVDecoder.SpirVMagic or SmolVDecoder.Magic)
            return Snippet(payload, cancellationToken);

        // Unity stores requirements followed by up to six (offset, size) stage pairs.
        var firstSnippet = payload.Length;
        var position = 4;
        var snippets = new List<(int Offset, int Size)>(6);
        for (var i = 0; i < 6 && position < firstSnippet; i++)
        {
            if (position > firstSnippet - 8) throw new InvalidDataException("Truncated SPIR-V snippet table.");
            var offset = BinaryPrimitives.ReadInt32LittleEndian(payload.Span[position..]);
            var size = BinaryPrimitives.ReadInt32LittleEndian(payload.Span[(position + 4)..]);
            position += 8;
            if (size == 0) continue;
            SourceGuard.ValidateRange(offset, size, payload.Length);
            firstSnippet = Math.Min(firstSnippet, offset);
            snippets.Add((offset, size));
        }
        if (snippets.Count == 0 || firstSnippet < position)
            throw new InvalidDataException("SPIR-V snippet table has no data or overlaps its payload.");
        var output = new StringBuilder();
        foreach (var (offset, size) in snippets)
            output.Append(Snippet(payload.Slice(offset, size), cancellationToken));
        return output.ToString();
    }

    private static string Snippet(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data.Span) == SmolVDecoder.Magic)
            data = SmolVDecoder.Decode(data.Span, cancellationToken);
        Validate(data.Span, cancellationToken);
        if (!MemoryMarshal.TryGetArray(data, out var array)) array = new ArraySegment<byte>(data.ToArray());
        using var stream = new MemoryStream(array.Array!, array.Offset, array.Count, writable: false);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            return Disassembler.Disassemble(Module.ReadFrom(stream));
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // The external parser also throws plain Exception for unsupported operands.
            throw new InvalidDataException($"SPIR-V disassembly failed: {ex.Message}", ex);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    private static void Validate(ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        if (data.Length < 20 || (data.Length & 3) != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(data) != SmolVDecoder.SpirVMagic)
            throw new InvalidDataException("Invalid SPIR-V header or length.");
        for (var position = 20; position < data.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var words = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]) >> 16;
            if (words == 0 || words > (data.Length - position) / 4)
                throw new InvalidDataException($"Invalid SPIR-V instruction length at 0x{position:X}.");
            position += (int)words * 4;
        }
    }
}
