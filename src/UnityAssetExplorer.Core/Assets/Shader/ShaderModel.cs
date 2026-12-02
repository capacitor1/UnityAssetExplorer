// Unity field ordering and enum values: AnimeStudio/AssetStudio (MIT).
// See THIRD-PARTY-NOTICES.md. Models and I/O are rewritten for bounded, lazy reads.
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Shader;

public enum ShaderGpuProgramType
{
    Unknown = 0, GLLegacy = 1, GLES31AEP = 2, GLES31 = 3, GLES3 = 4, GLES = 5,
    GLCore32 = 6, GLCore41 = 7, GLCore43 = 8,
    DX9VertexSM20 = 9, DX9VertexSM30 = 10, DX9PixelSM20 = 11, DX9PixelSM30 = 12,
    DX10Level9Vertex = 13, DX10Level9Pixel = 14,
    DX11VertexSM40 = 15, DX11VertexSM50 = 16, DX11PixelSM40 = 17, DX11PixelSM50 = 18,
    DX11GeometrySM40 = 19, DX11GeometrySM50 = 20, DX11HullSM50 = 21, DX11DomainSM50 = 22,
    MetalVS = 23, MetalFS = 24, SPIRV = 25,
    ConsoleVS = 26, ConsoleFS = 27, ConsoleHS = 28, ConsoleDS = 29, ConsoleGS = 30,
    RayTracing = 31, PS5NGGC = 32,
    /// <summary>Unity 6 combined per-pass program record carrying separate stage blobs in one entry.</summary>
    D3D11CombinedStage = 33,
}

public enum ShaderCompilerPlatform
{
    None = -1, GL = 0, D3D9 = 1, Xbox360 = 2, PS3 = 3, D3D11 = 4, GLES20 = 5,
    NaCl = 6, Flash = 7, D3D11_9x = 8, GLES3Plus = 9, PSP2 = 10, PS4 = 11,
    XboxOne = 12, PSM = 13, Metal = 14, OpenGLCore = 15, N3DS = 16, WiiU = 17,
    Vulkan = 18, Switch = 19, XboxOneD3D12 = 20, GameCoreXboxOne = 21,
    GameCoreScarlett = 22, PS5 = 23, PS5NGGC = 24,
}

public enum ShaderPropertyType { Color, Vector, Float, Range, Texture, Int }

[Flags]
public enum ShaderPropertyFlags
{
    None = 0, HideInInspector = 1, PerRendererData = 2, NoScaleOffset = 4, Normal = 8,
    HDR = 16, Gamma = 32, NonModifiableTextureData = 64, MainTexture = 128, MainColor = 256,
}

public enum ShaderPassType { Normal, Use, Grab }

public readonly record struct ShaderVector(float X, float Y, float Z, float W);
public readonly record struct ShaderFloatValue(float Value, string Name);

public sealed record ShaderProperty(
    string Name, string Description, string[] Attributes, ShaderPropertyType Type,
    ShaderPropertyFlags Flags, ShaderVector DefaultValue, string DefaultTexture, int TextureDimension);

public sealed record ShaderBlendState(
    ShaderFloatValue Source, ShaderFloatValue Destination, ShaderFloatValue SourceAlpha,
    ShaderFloatValue DestinationAlpha, ShaderFloatValue Operation, ShaderFloatValue AlphaOperation,
    ShaderFloatValue ColorMask);

public sealed record ShaderStencilState(
    ShaderFloatValue Pass, ShaderFloatValue Fail, ShaderFloatValue ZFail, ShaderFloatValue Compare);

public sealed class ShaderRenderState
{
    public required string Name { get; init; }
    public required ShaderBlendState[] Blend { get; init; }
    public bool SeparateBlend { get; init; }
    public ShaderFloatValue ZClip { get; init; } = new(1, string.Empty);
    public ShaderFloatValue ZTest { get; init; }
    public ShaderFloatValue ZWrite { get; init; }
    public ShaderFloatValue Cull { get; init; }
    public ShaderFloatValue Conservative { get; init; }
    public ShaderFloatValue OffsetFactor { get; init; }
    public ShaderFloatValue OffsetUnits { get; init; }
    public ShaderFloatValue AlphaToMask { get; init; }
    public required ShaderStencilState Stencil { get; init; }
    public required ShaderStencilState StencilFront { get; init; }
    public required ShaderStencilState StencilBack { get; init; }
    public ShaderFloatValue StencilReadMask { get; init; }
    public ShaderFloatValue StencilWriteMask { get; init; }
    public ShaderFloatValue StencilReference { get; init; }
    public ShaderFloatValue FogStart { get; init; }
    public ShaderFloatValue FogEnd { get; init; }
    public ShaderFloatValue FogDensity { get; init; }
    public ShaderVector FogColor { get; init; }
    public int FogMode { get; init; }
    public int GpuProgramId { get; init; }
    public required KeyValuePair<string, string>[] Tags { get; init; }
    public int Lod { get; init; }
    public bool Lighting { get; init; }
}

public sealed record ShaderSubProgramReference(
    uint BlobIndex, ShaderGpuProgramType ProgramType, sbyte HardwareTier, ushort[] KeywordIndices)
{
    /// <summary>Explicit opaque layout extension; retained as a borrowed slice, not interpreted as padding.</summary>
    public IRandomAccessSource? MetadataTrailer { get; init; }
}

public sealed record ShaderProgramInfo(
    ShaderSubProgramReference[] SubPrograms, ShaderSubProgramReference[][] PlayerSubPrograms);

public sealed record ShaderPass(
    ShaderPassType Type, ShaderRenderState State, ShaderProgramInfo[] Programs,
    string UseName, string Name, string TextureName, KeyValuePair<string, string>[] Tags)
{
    public IRandomAccessSource? MetadataTrailer { get; init; }
}

public sealed record ShaderSubShader(ShaderPass[] Passes, KeyValuePair<string, string>[] Tags, int Lod);

public sealed record ShaderParsedForm(
    ShaderProperty[] Properties, ShaderSubShader[] SubShaders, string[] KeywordNames,
    string Name, string CustomEditorName, string FallbackName);

public readonly record struct ShaderSegment(uint Offset, uint CompressedLength, uint DecompressedLength);
public sealed record ShaderPlatformInfo(ShaderCompilerPlatform Platform, ShaderSegment[] Segments,
    IRandomAccessSource? Blob = null);

/// <summary>
/// One plugin-declared per-platform table. Offsets/lengths and compressed blobs are borrowed and opaque;
/// decoding/decompression is a separate capability.
/// </summary>
public sealed record ShaderPlatformInfoTable(
    IReadOnlyList<uint> SubProgramInfoOffsets, IReadOnlyList<uint> SubProgramInfoLengths,
    IRandomAccessSource SubProgramInfoBlob, IRandomAccessSource CompressDictionary,
    IReadOnlyList<uint> SubProgramCodeOffsets, IReadOnlyList<uint> SubProgramCodeCompressedLengths,
    IReadOnlyList<uint> SubProgramCodeDecompressedLengths, IReadOnlyList<ulong> CompressMask,
    IRandomAccessSource CompressedCodeBlob);
/// <summary>One LOD's bytecode blob and the per-platform segment tables that address it.</summary>
internal sealed record ShaderSubShaderBlob(
    int Lod, IRandomAccessSource Blob, uint[][] Offsets, uint[][] CompressedLengths, uint[][] DecompressedLengths);

/// <summary>Streaming reference to a shader's external compressed program blob.</summary>
internal sealed record StreamingProgramBlob(int PlatformCount, string Path, long Offset, long Size);

/// <summary>Compression applied to a shader's streaming program blob segments.</summary>
public enum ShaderProgramBlobCompression
{
    Lz4 = 0,
    Zstd = 1,
}

/// <summary>Explicit layout/codec capabilities; profiles may compose these without game branches.</summary>
public sealed record ShaderReadOptions
{
    public bool UncompressedBlob { get; init; }
    public bool BlobDataBlocksAfterSentinel { get; init; }
    /// <summary>Four compression-metadata collections follow <c>compressedBlob</c> before the stage counts.</summary>
    public bool HasCompressedProgramMetadata { get; init; }
    public bool SplitKeywordIndices { get; init; }
    public bool HasAdditionalBlobFlag { get; init; }
    public bool HasProgramHash { get; init; }
    public bool HasInstancedStructuredBuffers { get; init; }
    /// <summary>Program parameter and common-parameter blocks end with descriptor-set bindings.</summary>
    public bool HasDescriptorSetParams { get; init; }
    /// <summary>Passes serialize SRP/HGECS instancing-variant booleans after the procedural flag.</summary>
    public bool HasExtraInstancingVariantFlags { get; init; }
    /// <summary>The parsed form stores a second keyword-name array for different material constant buffers.</summary>
    public bool HasDifferentMaterialCbKeywordNames { get; init; }
    /// <summary>The shader stores per-LOD bytecode in a sub-shader blob table instead of the flat blob.</summary>
    public bool HasShaderLodStreaming { get; init; }
    /// <summary>An Int32 compression type follows the stage-count table.</summary>
    public bool HasCompressionType { get; init; }
    /// <summary>Player subprograms use one combined record per pass with separate per-stage bytecode blobs.</summary>
    public bool HasCombinedStageProgram { get; init; }
    /// <summary>Texture parameters carry register-space/bind-count fields before the sampler index.</summary>
    public bool HasTextureRegisterSpace { get; init; }
    /// <summary>Texture parameters carry a sampler-space field after the sampler index.</summary>
    public bool HasSamplerSpace { get; init; }
    /// <summary>Buffer parameters carry register-space/bind-count fields.</summary>
    public bool HasBufferRegisterSpace { get; init; }
    /// <summary>A multi-draw variant boolean follows the other pass instancing flags.</summary>
    public bool HasMultiDrawVariant { get; init; }
    /// <summary>A UInt16 keyword-state-mask array follows each pass's tag map.</summary>
    public bool HasPassKeywordStateMask { get; init; }
    /// <summary>Per-platform info records replace the flat offset/length/blob tables.</summary>
    public bool HasPlatformInfos { get; init; }
    /// <summary>A bool+alignment and a subshader-binary LOD array precede the platform array.</summary>
    public bool HasExternalBlobPrefix { get; init; }
    /// <summary>
    /// After the LOD sub-shader blob table, one subprogram table per platform is followed by a
    /// streaming reference (offset/size/path) to the external compressed program blob.
    /// </summary>
    public bool HasStreamingProgramBlob { get; init; }
    /// <summary>Segment codec used by the streaming program blob (independent of the layout flag).</summary>
    public ShaderProgramBlobCompression StreamingProgramBlobCompression { get; init; }
    /// <summary>Non-modifiable texture entries are bare PPtrs, without property-name strings.</summary>
    public bool HasPointerOnlyNonModifiableTextures { get; init; }
    /// <summary>An Int32 follows the aligned <c>m_ShaderIsBaked</c> field.</summary>
    public bool HasTrailingShaderInt { get; init; }
    /// <summary>Format-declared opaque tail size after each ordinary subprogram, not a resource-size limit.</summary>
    public int SubProgramTrailerSize { get; init; }
    /// <summary>Format-declared opaque tail size at the end of each pass.</summary>
    public int PassTrailerSize { get; init; }
    /// <summary>Explicit alternate opaque object footer; replaces the standard dependency/baked footer.</summary>
    public int OpaqueFooterSize { get; init; }
    /// <summary>Retained for host compatibility; console bytecode is always preserved as labeled Base64.</summary>
    public bool PreserveOpaqueConsolePrograms { get; init; }
    public int? GpuProgramVersion { get; init; }
    public int? GpuProgramVersionCeiling { get; init; }
    public bool? HasPlayerSubPrograms { get; init; }
    public bool? HasPassEditorData { get; init; }
    public bool? HasStageCounts { get; init; }
    public bool? HasAssetReferenceFooter { get; init; }
}

