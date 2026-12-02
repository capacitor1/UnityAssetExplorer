using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Texture3D;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Export;

/// <summary>
/// Everything an export run needs. Immutable: one options instance can be shared by parallel
/// exporters.
/// </summary>
public sealed record ExportOptions
{
    public required string OutputDirectory { get; init; }

    public ExportLayout Layout { get; init; } = ExportLayout.ByTypeName;

    /// <summary>
    /// Animator GLB only. External (the default) writes each model into its own subdirectory with
    /// a readable <c>textures/&lt;name&gt;.png</c> set beside the GLB. Embedded keeps the previous
    /// BIN bufferView behavior. GameObject exports always embed unless they opt in.
    /// </summary>
    public ModelTextureStorage ModelTextureStorage { get; init; } = ModelTextureStorage.External;

    /// <summary>Normal Export or independent serialized Raw; both are always available.</summary>
    public ExportMode Mode { get; init; } = ExportMode.Export;

    /// <summary>
    /// TextAsset only: repair missing or wrong extensions using the container path, the asset name
    /// and a content sniff (JSON/XML/YAML). Default on, matching AnimeStudio's "restore extension".
    /// </summary>
    public bool RestoreTextAssetExtension { get; init; } = true;

    /// <summary>Animator model format. Default remains GLB; FBX is always binary.</summary>
    public AnimatorExportFormat AnimatorExportFormat { get; init; } = AnimatorExportFormat.Gltf;

    /// <summary>
    /// Texture3D container. DDS is the default volume format for DirectX tooling; KTX2 is the
    /// cross-platform alternative. Both preserve every mip and slice.
    /// </summary>
    public Texture3DExportFormat Texture3DExportFormat { get; init; } = Texture3DExportFormat.Dds;

    /// <summary>
    /// AudioClip payload policy. Default keeps the encoded payload and names it after the real
    /// container; WAV conversion is opt-in, managed and never initializes an audio device.
    /// FSB4/FSB5 are parsed by Fmod5Sharp.
    /// </summary>
    public AudioClipExportFormat AudioClipExportFormat { get; init; } = AudioClipExportFormat.OriginalPayload;

    /// <summary>Host-owned optional FBX backend, required only when <see cref="AnimatorExportFormat"/> is FBX.</summary>
    public IFbxExporter? FbxExporter { get; init; }

    /// <summary>
    /// TPL scheduling policy, not a limit on batch size. Defaults to the system processor count;
    /// any positive value or TPL's -1 (no scheduling cap) is accepted without a UAE upper bound.
    /// </summary>
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// The game <c>Managed</c> folder explicitly selected by the user. When null, no assemblies are
    /// used and MonoScript/MonoBehaviour fall back to raw/TypeTree data; nothing is discovered
    /// automatically. Assemblies are only read as metadata and IL, never executed.
    /// </summary>
    public string? AssemblyDirectory { get; init; }

    public CacheOptions? Cache { get; init; }

    /// <summary>
    /// Include AnimationClips in Animator GLBs. Default off; independent .anim export is always
    /// available and never suppressed by binding. Off also avoids controller/clip decoding.
    /// </summary>
    public bool BindAnimatorAnimationClips { get; init; }

    /// <summary>
    /// Explicit clips to bind when the option above is on. Empty means use the Animator's
    /// controller, applying override controllers. These entries retain their own file identity.
    /// </summary>
    public IReadOnlyList<AssetEntry> AnimatorAnimationClips { get; init; } = [];

    /// <summary>
    /// Host-owned ACL decoder used only when a selected Clip contains encoded ACL data. Core
    /// defines the interface; a host may inject the audited native implementation.
    /// </summary>
    public IAclDecoder? AclDecoder { get; init; }

}
