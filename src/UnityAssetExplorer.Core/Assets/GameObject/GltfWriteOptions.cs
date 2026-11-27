using UnityAssetExplorer.Core.Export;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>
/// Per-write glTF storage choices. The default remains embedded so existing direct-writer
/// callers and GameObject exports keep their current bytes.
/// </summary>
public sealed class GltfWriteOptions
{
    /// <summary>Embedded images and a BIN chunk, matching the original writer behavior.</summary>
    public static GltfWriteOptions Embedded { get; } = new();

    public ModelTextureStorage TextureStorage { get; init; } = ModelTextureStorage.Embedded;

    /// <summary>
    /// External mode only: publishes one image and returns its relative glTF URI. The writer
    /// calls this once per unique image before any GLB bytes are committed; throwing leaves the
    /// caller's temporary GLB uncommitted rather than referencing a missing file.
    /// </summary>
    public Func<GltfImage, string>? ExternalImageUri { get; init; }
}
