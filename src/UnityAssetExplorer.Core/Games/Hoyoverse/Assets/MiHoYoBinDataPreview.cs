using System.Text.Json;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Games.Hoyoverse.Assets;

/// <summary>Current plaintext JSON or lazy binary payload preview; no transformation/XOR.</summary>
public sealed class MiHoYoBinDataPreview : IAssetPreviewProvider
{
    public int ClassId => 1208;
    public AssetPreview Create(AssetPreviewContext context, AssetEntry entry)
    {
        var data = MiHoYoBinDataView.Read(entry, context.CancellationToken);
        if (PayloadJsonWriter.LooksComposite(data.Payload, context.CancellationToken))
        {
            try { return context.Json(stream => PayloadJsonWriter.Write(data.Payload, stream, context.CancellationToken), "MiHoYoBinData JSON"); }
            catch (JsonException) { } // Invalid JSON stays binary, exactly as in normal export.
        }
        return AssetPreview.Text(new PreviewBinaryDocument(data.Payload), $"MiHoYoBinData payload — {data.Payload.Length} bytes");
    }
}

