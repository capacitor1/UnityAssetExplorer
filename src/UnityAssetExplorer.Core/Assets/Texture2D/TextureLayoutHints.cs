namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>Explicit physical layout facts, supplied by plugin/type metadata rather than game branches.</summary>
public static class TextureLayoutHints
{
    public const string HasStreamingMipmaps = "texture.hasStreamingMipmaps";
    public const string HasStreamingMipmapsPriority = "texture.hasStreamingMipmapsPriority";
    public const string StreamingOffset64Bit = "texture.streamingOffset64Bit";
    public const string HasTextureGroup = "texture.hasTextureGroup";
    /// <summary>An <c>m_IsPreProcessed</c> byte is serialized even before the stock 2020 gate.</summary>
    public const string HasIsPreProcessed = "texture.hasIsPreProcessed";
    /// <summary>A byte flag plus 4-byte alignment follows the streaming-mipmap priority.</summary>
    public const string HasIsCompressed = "texture.hasIsCompressed";
    /// <summary>A UInt32 external-mip-relative index precedes StreamingInfo when image data is external.</summary>
    public const string HasExternalMipRelativeIndex = "texture.hasExternalMipRelativeIndex";
}
