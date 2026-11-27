using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>
/// A Unity object pointer: <c>m_FileID</c> (0 = same file, 1-based external index otherwise)
/// and <c>m_PathID</c>. SerializedFile version 14 widened the path id to 64 bits.
/// </summary>
public readonly record struct PPtr(int FileId, long PathId)
{
    public bool IsNull => FileId == 0 && PathId == 0;

    public static PPtr Read(ref SourceCursor cursor, uint serializedFileVersion)
    {
        var fileId = cursor.ReadInt32();
        var pathId = serializedFileVersion >= 14 ? cursor.ReadInt64() : cursor.ReadInt32();
        return new PPtr(fileId, pathId);
    }

    public static PPtr Read(ref ByteCursor cursor, uint serializedFileVersion)
    {
        var fileId = cursor.ReadInt32();
        var pathId = serializedFileVersion >= 14 ? cursor.ReadInt64() : cursor.ReadInt32();
        return new PPtr(fileId, pathId);
    }

    public override string ToString() => $"file={FileId} path={PathId}";
}
