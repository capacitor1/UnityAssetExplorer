namespace UnityAssetExplorer.Core.IO;

/// <summary>
/// Compares logical views by the byte range they address. Slice chains collapse to the storage
/// they were cut from, so two independently created views of the same bytes compare equal while
/// unrelated sources (including separate opens of the same file) never do.
/// </summary>
internal static class SourceIdentity
{
    public static bool SameRange(IRandomAccessSource first, IRandomAccessSource second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        if (first.Length != second.Length) return false;

        var (firstRoot, firstOffset) = Resolve(first);
        var (secondRoot, secondOffset) = Resolve(second);
        return firstOffset == secondOffset && ReferenceEquals(firstRoot, secondRoot);
    }

    private static (IRandomAccessSource Root, long Offset) Resolve(IRandomAccessSource source)
    {
        long offset = 0;
        while (source is SourceSlice slice)
        {
            offset = checked(offset + slice.ParentOffset);
            source = slice.ParentSource;
        }

        return (source, offset);
    }
}
