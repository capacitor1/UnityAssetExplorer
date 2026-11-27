namespace UnityAssetExplorer.Core.IO;

internal static class SourceGuard
{
    public static void ValidateRange(long offset, long length, long sourceLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        if (offset > sourceLength || length > sourceLength - offset)
        {
            throw new ArgumentOutOfRangeException(
                nameof(length),
                $"Range 0x{offset:X}+0x{length:X} exceeds source length 0x{sourceLength:X}.");
        }
    }

    public static void ValidateRead(long offset, int count, long sourceLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (offset > sourceLength || count > sourceLength - offset)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                $"Read 0x{offset:X}+0x{count:X} exceeds source length 0x{sourceLength:X}.");
        }
    }
}
