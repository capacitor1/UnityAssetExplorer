using System.Buffers.Binary;

namespace UnityAssetExplorer.Core.Assets.Shader;

public readonly record struct ShaderBytecodeRange(int Offset, int Length);

/// <summary>Finds the actual DXBC container, excluding Unity/private prefix and trailing bytes.</summary>
public static class DxbcContainer
{
    public static ShaderBytecodeRange Locate(ReadOnlySpan<byte> payload)
    {
        ShaderBytecodeRange? found = null;
        var position = 0;
        while (position <= payload.Length - 4)
        {
            var relative = payload[position..].IndexOf("DXBC"u8);
            if (relative < 0) break;
            position += relative;
            var candidate = payload[position..];
            if (TryGetLength(candidate, out var length))
            {
                if (found is not null)
                    throw new InvalidDataException("Multiple valid DXBC containers in one GPU program.");
                found = new(position, length);
                position += length;
            }
            else position += 4;
        }
        return found ?? throw new InvalidDataException("No complete DXBC container in the GPU program.");
    }

    public static bool TryGetLength(ReadOnlySpan<byte> bytes, out int length)
    {
        length = 0;
        if (bytes.Length < 32 || !bytes.StartsWith("DXBC"u8)) return false;
        var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[24..]);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]);
        if (size < 32 || size > bytes.Length || count > (size - 32) / 4 || count == 0) return false;
        var headerSize = 32 + (long)count * 4;
        for (var i = 0; i < count; i++)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(32 + i * 4)..]);
            if (offset < headerSize || offset > size - 8) return false;
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(int)(offset + 4)..]);
            if (chunkSize > size - offset - 8) return false;
        }
        length = (int)size;
        return true;
    }
}
