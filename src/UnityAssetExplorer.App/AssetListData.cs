using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.App;

/// <summary>Worker-prepared list metadata. Binding controls never traverses the full catalog.</summary>
internal sealed record AssetListData(AssetClassGroup[] Classes, IReadOnlyList<(int ClassId, string TypeName, int Count)> Types)
{
    public static AssetListData Prepare(AssetCatalog catalog, IReadOnlyList<AssetFile> files,
        IProgress<AssetLoadProgress>? progress, CancellationToken cancellationToken)
    {
        var total = checked(files.Count + 1);
        progress?.Report(new(AssetLoadStage.PreparingAssetList, 0, total, AppI18n.T("app.load.classSummaries")));
        // A version/class summary only needs one lightweight representative. No payloads or
        // per-object controls are created, even for a very large installation.
        var byVersion = new Dictionary<string, SortedDictionary<int, AssetClassRow>>(StringComparer.Ordinal);
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[i];
            if (!byVersion.TryGetValue(file.UnityVersion, out var types))
            {
                types = [];
                byVersion.Add(file.UnityVersion, types);
            }
            foreach (var type in file.Index.Types)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = type.ScriptTypeIndex >= 0 ? -1 - type.ScriptTypeIndex : type.ClassId;
                if (!types.TryGetValue(key, out var existing) || (existing.Type.Type is null && type.Type is not null))
                    types[key] = new(file, type);
            }
            if ((i & 15) == 0 || i + 1 == files.Count)
                progress?.Report(new(AssetLoadStage.PreparingAssetList, i + 1, total, AppI18n.T("app.load.classSummaries")));
        }
        cancellationToken.ThrowIfCancellationRequested();
        var groups = byVersion.OrderByDescending(static pair => pair.Key, StringComparer.Ordinal)
            .Select(static pair => new AssetClassGroup(pair.Key, [.. pair.Value.Values])).ToArray();
        var summary = catalog.SummarizeByType();
        // The last unit is deliberately reserved for the UI's actual list binding.
        progress?.Report(new(AssetLoadStage.PreparingAssetList, files.Count, total, AppI18n.T("app.load.waitingBinding")));
        return new(groups, summary);
    }
}

internal sealed record AssetClassGroup(string UnityVersion, AssetClassRow[] Rows);
internal sealed record AssetClassRow(AssetFile File, SerializedType Type);
