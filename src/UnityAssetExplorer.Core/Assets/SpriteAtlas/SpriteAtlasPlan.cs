using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.SpriteAtlas;

/// <summary>Batch-local reverse links for builds that leave Sprite.m_SpriteAtlas null.</summary>
internal sealed class SpriteAtlasPlan
{
    private readonly Dictionary<AssetEntry, List<AssetEntry>> _bySprite = [];

    internal SpriteAtlasPlan(AssetCatalog catalog,
        DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        foreach (var atlasEntry in catalog.OfClass((int)ClassId.SpriteAtlas))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Common.PPtr[] sprites;
            try { sprites = SpriteAtlasView.ReadPackedSprites(atlasEntry, cancellationToken); }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException)
            {
                diagnostics.Add(new(DiagnosticSeverity.Warning, $"SpriteAtlas reverse links could not be built: {ex.Message}", atlasEntry.File.DisplayPath,
                    atlasEntry.Info.DataOffset, atlasEntry.PathId, ex));
                continue;
            }
            foreach (var pointer in sprites)
            {
                var sprite = catalog.Resolve(pointer, atlasEntry.File);
                if (sprite?.ClassId != (int)ClassId.Sprite) continue;
                if (!_bySprite.TryGetValue(sprite, out var list)) _bySprite.Add(sprite, list = []);
                if (!list.Contains(atlasEntry)) list.Add(atlasEntry);
            }
        }
    }

    internal AssetEntry? Find(AssetEntry sprite, Func<AssetEntry, SpriteAtlasView> read)
    {
        if (!_bySprite.TryGetValue(sprite, out var candidates)) return null;
        if (candidates.Count == 1) return candidates[0];
        // AnimeStudio prefers a full-resolution master over a variant. Multiple masters (or
        // multiple variants without a master) are genuinely ambiguous, not a reason to guess.
        var masters = candidates.Where(entry => !read(entry).IsVariant).ToArray();
        var choices = masters.Length == 0 ? candidates : masters.AsEnumerable();
        using var iterator = choices.GetEnumerator();
        if (!iterator.MoveNext()) return null;
        var result = iterator.Current;
        if (iterator.MoveNext()) throw new InvalidDataException($"Sprite {sprite.PathId} belongs to multiple SpriteAtlases; its render data is ambiguous.");
        return result;
    }
}
