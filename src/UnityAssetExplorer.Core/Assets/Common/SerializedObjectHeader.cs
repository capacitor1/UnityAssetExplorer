using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Common;

/// <summary>The editor-only Object/EditorExtension prefix, shared by asset and component bodies.</summary>
internal static class SerializedObjectHeader
{
    public static void SkipEditorExtension(SourceCursor cursor, uint fileVersion, int targetPlatform)
    {
        if (targetPlatform == -2)
        {
            // HideFlags followed by corresponding-source and prefab-instance pointers.
            cursor.Skip(4 + 2 * (fileVersion >= 14 ? 12 : 8));
        }
    }
}
