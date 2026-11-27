namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// How a model GLB stores its PNG images. GLB permits both embedded BIN bufferViews and
/// external relative <c>uri</c> references, so this is a storage choice, not a format change.
/// </summary>
public enum ModelTextureStorage
{
    /// <summary>Content-addressed PNG files next to the model directory; GLB images use a relative URI.</summary>
    External = 0,

    /// <summary>PNG bytes streamed into the GLB BIN chunk and referenced by an image bufferView.</summary>
    Embedded = 1,
}
