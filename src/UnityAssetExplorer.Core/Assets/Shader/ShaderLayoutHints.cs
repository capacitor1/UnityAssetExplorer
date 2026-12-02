namespace UnityAssetExplorer.Core.Assets.Shader;

/// <summary>Explicit physical layout facts, supplied by plugin/type metadata rather than game branches.</summary>
public static class ShaderLayoutHints
{
    /// <summary>Every program parameter block ends with a descriptor-set parameter array.</summary>
    public const string HasDescriptorSetParams = "shader.hasDescriptorSetParams";

    /// <summary>A pass serializes the SRP and HGECS instancing-variant booleans after the procedural flag.</summary>
    public const string HasExtraInstancingVariantFlags = "shader.hasExtraInstancingVariantFlags";

    /// <summary>The parsed form serializes a different-material constant-buffer keyword name array.</summary>
    public const string HasDifferentMaterialCbKeywordNames = "shader.hasDifferentMaterialCbKeywordNames";

    /// <summary>The shader serializes an LOD-streaming boolean and per-LOD sub-shader blob table.</summary>
    public const string HasShaderLodStreaming = "shader.hasShaderLodStreaming";

    /// <summary>An Int32 compression type follows the stage-count table.</summary>
    public const string HasCompressionType = "shader.hasCompressionType";

    /// <summary>Each player program entry carries separate per-stage bytecode blobs in a combined record.</summary>
    public const string HasCombinedStageProgram = "shader.hasCombinedStageProgram";

    /// <summary>Texture parameters carry extra register-space and bind-count fields before the sampler index.</summary>
    public const string HasTextureRegisterSpace = "shader.hasTextureRegisterSpace";

    /// <summary>Texture parameters carry an extra sampler-space field after the sampler index.</summary>
    public const string HasSamplerSpace = "shader.hasSamplerSpace";

    /// <summary>Buffer parameters carry extra register-space and bind-count fields.</summary>
    public const string HasBufferRegisterSpace = "shader.hasBufferRegisterSpace";

    /// <summary>A multi-draw variant boolean follows the other pass instancing flags.</summary>
    public const string HasMultiDrawVariant = "shader.hasMultiDrawVariant";

    /// <summary>A UInt16 keyword-state-mask array follows each pass's tag map, including older versions.</summary>
    public const string HasPassKeywordStateMask = "shader.hasPassKeywordStateMask";

    /// <summary>Per-platform info records replace the flat offset/length/blob tables.</summary>
    public const string HasPlatformInfos = "shader.hasPlatformInfos";

    /// <summary>An external-blob prefix precedes the platform array: a bool+alignment and an Int32
    /// subshader-binary LOD array.</summary>
    public const string HasExternalBlobPrefix = "shader.hasExternalBlobPrefix";

    /// <summary>
    /// After the LOD sub-shader blob table, the shader stores one subprogram table per platform
    /// followed by a streaming reference to the external compressed program blob. When that
    /// structure does not validate, the reader rewinds and uses the legacy tail (platform array
    /// directly after the LOD blobs), so older assets remain readable.
    /// </summary>
    public const string HasStreamingProgramBlob = "shader.hasStreamingProgramBlob";

    /// <summary>Codec of the streaming program blob's segments, as <see cref="ShaderProgramBlobCompression"/>.</summary>
    public const string StreamingProgramBlobCompression = "shader.streamingProgramBlobCompression";

    /// <summary>Non-modifiable texture entries are bare PPtrs without a leading property-name string.</summary>
    public const string HasPointerOnlyNonModifiableTextures = "shader.hasPointerOnlyNonModifiableTextures";

    /// <summary>An Int32 follows the aligned <c>m_ShaderIsBaked</c> field.</summary>
    public const string HasTrailingShaderInt = "shader.hasTrailingShaderInt";

    /// <summary>A -1 sentinel in the compressed blob is followed by the real blob-data-block array.</summary>
    public const string HasBlobDataBlocksAfterSentinel = "shader.blobDataBlocksAfterSentinel";

    /// <summary>
    /// The flat tail stores four compression-metadata collections after <c>compressedBlob</c> and
    /// before <c>stageCounts</c>: per-platform dictionaries (<c>vector&lt;vector&lt;byte&gt;&gt;</c>),
    /// per-platform masks (<c>vector&lt;vector&lt;UInt64&gt;&gt;</c>), a codec byte array, and one
    /// 16-byte hash per compressed blob. Bytes are skipped; their semantics are not inferred here.
    /// </summary>
    public const string HasCompressedProgramMetadata = "shader.hasCompressedProgramMetadata";

    /// <summary>The program blob is stored raw; same-length segments are not LZ4 frames.</summary>
    public const string HasUncompressedBlob = "shader.uncompressedBlob";
}

