using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Font;

/// <summary>
/// Resolves the atlas texture of a custom bitmap font. Unity's legacy font layout stores the
/// texture directly in <c>m_Texture</c>; some games (for example Azure Promilia) leave it null and
/// put the atlas on the default material's <c>_MainTex</c> instead. This is a reference-chain
/// lookup only: no file-name or content guessing.
/// </summary>
internal static class FontAtlas
{
    internal static AssetEntry? TryResolve(AssetCatalog catalog, AssetFile file, FontView font)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(font);
        try
        {
            if (!font.Texture.IsNull)
            {
                var direct = catalog.Resolve(font.Texture, file);
                if (direct is { ClassId: (int)ClassId.Texture2D }) return direct;
            }

            if (font.DefaultMaterial.IsNull) return null;
            var material = catalog.Resolve(font.DefaultMaterial, file);
            if (material is not { ClassId: (int)ClassId.Material }) return null;
            var view = MaterialView.Read(material);
            MaterialTexture? texture = null;
            var textures = view.Info.Textures;
            for (var i = 0; i < textures.Count; i++)
            {
                if (string.Equals(textures[i].Name, "_MainTex", StringComparison.OrdinalIgnoreCase))
                {
                    texture = textures[i];
                    break;
                }
            }
            if (texture is null && textures.Count > 0) texture = textures[0];
            if (texture is null) return null;
            var resolved = catalog.Resolve(texture.Texture, material.File);
            return resolved is { ClassId: (int)ClassId.Texture2D } ? resolved : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or
                                       ArgumentException or EndOfStreamException)
        {
            // A broken material/texture reference must not turn a parsable bitmap font into a
            // layout failure; the caller reports an unresolved atlas instead.
            return null;
        }
    }
}
