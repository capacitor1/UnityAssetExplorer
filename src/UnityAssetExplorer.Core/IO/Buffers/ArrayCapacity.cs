using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.IO.Buffers;

/// <summary>Checks the CLR's array representation, not an application-defined resource quota.</summary>
internal static class ArrayCapacity
{
    public static int Length(long count)
    {
        if (count < 0)
        {
            throw new InvalidDataException($"Negative array length {count}.");
        }

        if (count > Array.MaxLength)
        {
            throw new SystemCapacityException(
                $"Requested array length {count} exceeds CLR Array.MaxLength ({Array.MaxLength}).");
        }

        return (int)count;
    }
}
