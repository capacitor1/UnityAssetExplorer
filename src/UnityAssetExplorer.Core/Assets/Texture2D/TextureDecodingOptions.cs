namespace UnityAssetExplorer.Core.Assets.Texture2D;

/// <summary>Which managed implementation decodes BCn formats that both backends support.</summary>
public enum BcDecoderBackend
{
    /// <summary>The existing BCnEncoder.Net path, which is the validated default.</summary>
    BuiltIn = 0,

    /// <summary>AssetRipper.TextureDecoder, also managed, available as an alternative.</summary>
    AssetRipper = 1,
}

/// <summary>
/// Session-scoped texture decoding choices. The host copies these into the session at load time;
/// changing them takes effect on the next load. They are strategy choices, not data limits.
/// </summary>
public sealed record TextureDecodingOptions
{
    public BcDecoderBackend BcDecoder { get; init; } = BcDecoderBackend.BuiltIn;

    /// <summary>
    /// Preserve HDR-capable standalone Texture2D assets (RGBAHalf and ASTC HDR) as Radiance
    /// <c>.hdr</c> instead of downgrading to 8-bit PNG. Defaults to on; model/Spine/Live2D
    /// texture payloads remain PNG because those formats define LDR image references.
    /// </summary>
    public bool PreserveHdrTextures { get; init; } = true;
}
