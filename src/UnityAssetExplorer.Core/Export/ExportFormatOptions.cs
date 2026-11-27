namespace UnityAssetExplorer.Core.Export;

/// <summary>Animator model container. FBX is optional and always binary (no ASCII switch).</summary>
public enum AnimatorExportFormat
{
    Gltf = 0,
    FbxBinary = 1,
}

/// <summary>
/// AudioClip payload policy. The default preserves the original FSB bytes; WAV conversion is
/// opt-in and never initializes an audio device.
/// </summary>
public enum AudioClipExportFormat
{
    OriginalFsb = 0,
    Wav = 1,
}
