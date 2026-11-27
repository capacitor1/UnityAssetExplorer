using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Games.Genshin.Assets;

/// <summary>
/// GI Live's SpineAtlasAsset serializes the atlas text directly after m_Name:
/// <c>atlasText:string</c>, <c>materials:PPtr&lt;Material&gt;[]</c>. The slot name is semantic;
/// the core Spine exporter never contains the GI script name or this field order.
/// </summary>
internal sealed class GenshinInlineAssetTextProvider : IInlineAssetTextProvider
{
    private const string SpineAtlasSlot = "spine.atlasText";
    private const string SpineAtlasScript = "Spine.Unity.SpineAtlasAsset";

    public string Name => "gi-live.spine-atlas-text";

    public bool TryRead(AssetEntry entry, string scriptFullName, string slot, out InlineAssetText value,
        CancellationToken cancellationToken = default)
    {
        value = null!;
        if (!string.Equals(slot, SpineAtlasSlot, StringComparison.Ordinal) ||
            !string.Equals(scriptFullName, SpineAtlasScript, StringComparison.Ordinal))
        {
            return false;
        }

        using var source = entry.Open();
        var view = MonoBehaviourView.Read(entry, cancellationToken);
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        // The cursor buffer covers one window; a 64 KiB buffer per open would be paid on every call.
        var cursor = new SourceCursor(source, view.PayloadOffset, source.Length - view.PayloadOffset, order,
            bufferSize: (int)Math.Min(32 << 10, source.Length - view.PayloadOffset), cancellationToken: cancellationToken);
        var text = cursor.ReadAlignedString();
        var pptrSize = entry.File.Index.Header.Version >= 14 ? 12 : 8;
        var count = cursor.ReadCount(pptrSize);
        var materials = new PPtr[count];
        for (var i = 0; i < count; i++)
            materials[i] = PPtr.Read(ref cursor, entry.File.Index.Header.Version);
        value = new InlineAssetText(text, materials);
        return true;
    }
}
