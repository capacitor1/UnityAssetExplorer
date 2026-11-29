namespace UnityAssetExplorer.Core.Export;

/// <summary>Animator model container. FBX is optional and always binary (no ASCII switch).</summary>
public enum AnimatorExportFormat
{
    Gltf = 0,
    FbxBinary = 1,
}

/// <summary>
/// AudioClip payload policy. The default keeps the encoded bytes and names them after the real
/// container (FSB4/FSB5, ISOBMFF/MP4, WAV, Ogg, MP3); WAV conversion is opt-in and never
/// initializes an audio device.
/// </summary>
public enum AudioClipExportFormat
{
    /// <summary>Keep the encoded payload; the export extension follows the real container.</summary>
    OriginalPayload = 0,
    Wav = 1,
}
