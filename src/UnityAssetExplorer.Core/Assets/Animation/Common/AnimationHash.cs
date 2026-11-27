using System.Text;

namespace UnityAssetExplorer.Core.Assets.Animation.Common;

/// <summary>CRC32 of UTF-8 paths/properties, as serialized in Unity animation bindings.</summary>
public static class AnimationHash
{
    // Table-driven CRC32 (IEEE 802.3). Rebuilding this with a per-bit loop cost eight iterations
    // per byte on a path that runs once per node and once per curve per binding.
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) == 0 ? value >> 1 : (value >> 1) ^ 0xEDB8_8320;
            table[i] = value;
        }
        return table;
    }

    public static uint Compute(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var crc = 0xFFFF_FFFFu;
        var remaining = value.AsSpan();
        Span<byte> buffer = stackalloc byte[512];
        var table = Table;
        while (!remaining.IsEmpty)
        {
            var count = Math.Min(remaining.Length, 128);
            if (count < remaining.Length && char.IsHighSurrogate(remaining[count - 1])) count--;
            var written = Encoding.UTF8.GetBytes(remaining[..count], buffer);
            foreach (var b in buffer[..written])
                crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            remaining = remaining[count..];
        }
        return crc ^ 0xFFFF_FFFF;
    }
}
