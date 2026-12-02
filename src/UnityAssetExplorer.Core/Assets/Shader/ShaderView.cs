// Shader field order: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Shader;

/// <summary>ShaderLab metadata plus lazy slices for script and platform bytecode blobs.</summary>
public sealed class ShaderView
{
    private readonly IRandomAccessSource _objectSource;
    private readonly IRandomAccessSource? _script;

    private ShaderView(IRandomAccessSource source, UnityVersion version, ShaderReadOptions options,
        string name, ShaderParsedForm? parsedForm, IRandomAccessSource? script, string? pathName,
        IRandomAccessSource blob, ShaderPlatformInfo[] platforms, long serializedBytesConsumed,
        IReadOnlyList<ShaderSubShaderBlob> subShaderBlobs, IRandomAccessSource? opaqueFooter = null,
        IRandomAccessSource? assetGuid = null, long? assetLocalIdentifier = null,
        IReadOnlyList<ShaderPlatformInfoTable>? platformInfoTables = null, bool bigEndian = false,
        string? streamingBlobPath = null, long streamingBlobOffset = 0,
        long streamingBlobSize = 0, IReadOnlyList<byte[]>? streamingProgramTableBytes = null,
        IReadOnlyList<IRandomAccessSource>? compressedProgramDictionaries = null,
        IReadOnlyList<ShaderProgramBlobCompression>? compressedProgramCodecs = null)
    {
        _objectSource = source;
        _script = script;
        IsBigEndian = bigEndian;
        Version = version;
        ReadOptions = options;
        Name = name;
        ParsedForm = parsedForm;
        PathName = pathName;
        Blob = blob;
        Platforms = platforms;
        SubShaderBlobs = subShaderBlobs;
        SerializedBytesConsumed = serializedBytesConsumed;
        OpaqueFooter = opaqueFooter;
        AssetGuidBytes = assetGuid;
        AssetLocalIdentifier = assetLocalIdentifier;
        PlatformInfoTables = platformInfoTables ?? [];
        DiagnosticFile = source.Name;
        StreamingProgramBlobPath = streamingBlobPath;
        StreamingProgramBlobOffset = streamingBlobOffset;
        StreamingProgramBlobSize = streamingBlobSize;
        StreamingProgramTableBytes = streamingProgramTableBytes ?? [];
        CompressedProgramDictionaries = compressedProgramDictionaries ?? [];
        CompressedProgramCodecs = compressedProgramCodecs ?? [];
    }

    public string Name { get; }
    public ShaderParsedForm? ParsedForm { get; }
    public string? PathName { get; }
    public bool HasScript => _script is not null;
    public long ScriptLength => _script?.Length ?? 0;
    public IReadOnlyList<ShaderPlatformInfo> Platforms { get; }
    /// <summary>Per-LOD bytecode blobs; empty when the shader uses the flat blob.</summary>
    internal IReadOnlyList<ShaderSubShaderBlob> SubShaderBlobs { get; }
    public long SerializedBytesConsumed { get; }
    /// <summary>Borrowed, uninterpreted bytes from an explicitly selected alternate footer layout.</summary>
    public IRandomAccessSource? OpaqueFooter { get; }
    /// <summary>Original 16-byte Unity asset GUID, without assuming System.Guid byte ordering.</summary>
    public IRandomAccessSource? AssetGuidBytes { get; }
    public long? AssetLocalIdentifier { get; }
    /// <summary>Plugin-declared per-platform tables; empty for the standard flat blob layout.</summary>
    public IReadOnlyList<ShaderPlatformInfoTable> PlatformInfoTables { get; }
    internal IRandomAccessSource Blob { get; private set; }

    /// <summary>Streaming reference to the external compressed program blob (path is archive-relative).</summary>
    internal string? StreamingProgramBlobPath { get; }
    internal long StreamingProgramBlobOffset { get; }
    internal long StreamingProgramBlobSize { get; }
    /// <summary>Per-platform subprogram tables stored in the object instead of the decompressed blob.</summary>
    internal IReadOnlyList<byte[]> StreamingProgramTableBytes { get; }

    /// <summary>Per-platform preset dictionaries for the compressed program segments; may be empty.</summary>
    internal IReadOnlyList<IRandomAccessSource> CompressedProgramDictionaries { get; }

    /// <summary>Per-platform program segment codecs declared by the shader's compression metadata.</summary>
    internal IReadOnlyList<ShaderProgramBlobCompression> CompressedProgramCodecs { get; }
    internal IRandomAccessSource? ScriptSource => _script;
    /// <summary>Byte order of the declaring file; GPU program records inside blobs follow it.</summary>
    internal bool IsBigEndian { get; }
    internal UnityVersion Version { get; }
    internal ShaderReadOptions ReadOptions { get; }
    internal string DiagnosticFile { get; private set; }
    internal long DiagnosticOffset { get; private set; }

    /// <summary>
    /// Reads a browser name without building ShaderLab models or reading script/bytecode data.
    /// Only metadata preceding the parsed-form name is validated; this is not a full Shader parse.
    /// </summary>
    public static string ReadName(AssetEntry entry,
        ShaderReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)Formats.SerializedFile.ClassId.Shader)
            throw new InvalidDataException($"Object {entry.PathId} is not a Shader.");
        cancellationToken.ThrowIfCancellationRequested();

        using var source = entry.Open();
        return ReadObjectName(source, UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Endianess != 0, entry.File.TargetPlatform,
            entry.File.Index.Header.Version, OptionsFor(entry, options), cancellationToken);
    }

    public static ShaderView Read(AssetEntry entry,
        ShaderReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)Formats.SerializedFile.ClassId.Shader)
            throw new InvalidDataException($"Object {entry.PathId} is not a Shader.");

        options = OptionsFor(entry, options);
        var shader = ReadObject(entry.Open(), UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Endianess != 0, entry.File.TargetPlatform,
            entry.File.Index.Header.Version, options, cancellationToken);
        shader.DiagnosticFile = entry.File.DisplayPath;
        shader.DiagnosticOffset = entry.Info.DataOffset;
        shader.AttachStreamingProgramBlob(entry.File);
        return shader;
    }

    /// <summary>
    /// Resolves the shader's streaming reference through the owning file's external table. A missing
    /// resource is not fatal: ShaderLab metadata stays readable and export reports the absent blob.
    /// </summary>
    private void AttachStreamingProgramBlob(AssetFile file)
    {
        if (StreamingProgramBlobPath is null || StreamingProgramBlobSize <= 0) return;
        IRandomAccessSource? source;
        try
        {
            source = file.ResolveExternal(StreamingProgramBlobPath);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or
                                       NotSupportedException or ArgumentException or OverflowException)
        {
            return;
        }
        if (source is null) return;
        try
        {
            Blob = source.Slice(StreamingProgramBlobOffset, StreamingProgramBlobSize, StreamingProgramBlobPath);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            // Keep the parsed metadata; the caller sees an unresolved/empty blob for export.
        }
    }

    private static ShaderReadOptions OptionsFor(AssetEntry entry, ShaderReadOptions? options)
    {
        options ??= new ShaderReadOptions();
        var hints = entry.Hints;
        options = options with
        {
            UncompressedBlob = options.UncompressedBlob || hints.GetBool(ShaderLayoutHints.HasUncompressedBlob),
            BlobDataBlocksAfterSentinel = options.BlobDataBlocksAfterSentinel || hints.GetBool(ShaderLayoutHints.HasBlobDataBlocksAfterSentinel),
            HasCompressedProgramMetadata = options.HasCompressedProgramMetadata ||
                hints.GetBool(ShaderLayoutHints.HasCompressedProgramMetadata),
            SplitKeywordIndices = options.SplitKeywordIndices || hints.GetBool("shader.splitKeywordIndices"),
            HasAdditionalBlobFlag = options.HasAdditionalBlobFlag || hints.GetBool("shader.hasAdditionalBlobFlag"),
            HasProgramHash = options.HasProgramHash || hints.GetBool("shader.hasProgramHash"),
            HasInstancedStructuredBuffers = options.HasInstancedStructuredBuffers || hints.GetBool("shader.hasInstancedStructuredBuffers"),
            HasDescriptorSetParams = options.HasDescriptorSetParams || hints.GetBool(ShaderLayoutHints.HasDescriptorSetParams),
            HasExtraInstancingVariantFlags = options.HasExtraInstancingVariantFlags || hints.GetBool(ShaderLayoutHints.HasExtraInstancingVariantFlags),
            HasDifferentMaterialCbKeywordNames = options.HasDifferentMaterialCbKeywordNames || hints.GetBool(ShaderLayoutHints.HasDifferentMaterialCbKeywordNames),
            HasShaderLodStreaming = options.HasShaderLodStreaming || hints.GetBool(ShaderLayoutHints.HasShaderLodStreaming),
            HasCompressionType = options.HasCompressionType || hints.GetBool(ShaderLayoutHints.HasCompressionType),
            HasCombinedStageProgram = options.HasCombinedStageProgram || hints.GetBool(ShaderLayoutHints.HasCombinedStageProgram),
            HasTextureRegisterSpace = options.HasTextureRegisterSpace || hints.GetBool(ShaderLayoutHints.HasTextureRegisterSpace),
            HasSamplerSpace = options.HasSamplerSpace || hints.GetBool(ShaderLayoutHints.HasSamplerSpace),
            HasBufferRegisterSpace = options.HasBufferRegisterSpace || hints.GetBool(ShaderLayoutHints.HasBufferRegisterSpace),
            HasMultiDrawVariant = options.HasMultiDrawVariant || hints.GetBool(ShaderLayoutHints.HasMultiDrawVariant),
            HasPassKeywordStateMask = options.HasPassKeywordStateMask || hints.GetBool(ShaderLayoutHints.HasPassKeywordStateMask),
            HasPlatformInfos = options.HasPlatformInfos || hints.GetBool(ShaderLayoutHints.HasPlatformInfos),
            HasExternalBlobPrefix = options.HasExternalBlobPrefix || hints.GetBool(ShaderLayoutHints.HasExternalBlobPrefix),
            HasStreamingProgramBlob = options.HasStreamingProgramBlob ||
                hints.GetBool(ShaderLayoutHints.HasStreamingProgramBlob),
            StreamingProgramBlobCompression = options.StreamingProgramBlobCompression != ShaderProgramBlobCompression.Lz4
                ? options.StreamingProgramBlobCompression
                : (ShaderProgramBlobCompression)hints.GetInt(ShaderLayoutHints.StreamingProgramBlobCompression),
            HasPointerOnlyNonModifiableTextures = options.HasPointerOnlyNonModifiableTextures ||
                hints.GetBool(ShaderLayoutHints.HasPointerOnlyNonModifiableTextures),
            HasTrailingShaderInt = options.HasTrailingShaderInt || hints.GetBool(ShaderLayoutHints.HasTrailingShaderInt),
            SubProgramTrailerSize = options.SubProgramTrailerSize != 0 ? options.SubProgramTrailerSize : hints.GetInt("shader.subProgramTrailerSize"),
            PassTrailerSize = options.PassTrailerSize != 0 ? options.PassTrailerSize : hints.GetInt("shader.passTrailerSize"),
            OpaqueFooterSize = options.OpaqueFooterSize != 0 ? options.OpaqueFooterSize : hints.GetInt("shader.opaqueFooterSize"),
            PreserveOpaqueConsolePrograms = options.PreserveOpaqueConsolePrograms || hints.GetBool("shader.preserveOpaqueConsolePrograms"),
            GpuProgramVersion = options.GpuProgramVersion ?? hints.FindInt("shader.gpuProgramVersion"),
            GpuProgramVersionCeiling = options.GpuProgramVersionCeiling ?? hints.FindInt("shader.gpuProgramVersionCeiling"),
            HasPlayerSubPrograms = options.HasPlayerSubPrograms ?? hints.FindBool("shader.hasPlayerSubPrograms"),
            HasPassEditorData = options.HasPassEditorData ?? hints.FindBool("shader.hasPassEditorData"),
            HasStageCounts = options.HasStageCounts ?? hints.FindBool("shader.hasStageCounts"),
        };
        if (entry.HasTypeTree)
        {
            options = options with
            {
                HasPlayerSubPrograms = options.HasPlayerSubPrograms ?? entry.HasTypeField("m_PlayerSubPrograms"),
                HasPassEditorData = options.HasPassEditorData ?? entry.HasTypeField("m_EditorDataHash"),
                HasStageCounts = options.HasStageCounts ?? entry.HasTypeField("stageCounts"),
                HasAssetReferenceFooter = options.HasAssetReferenceFooter ??
                    (entry.HasTypeField("m_AssetGUID") && entry.HasTypeField("m_AssetLocalIdentifierInFile")),
                SplitKeywordIndices = options.SplitKeywordIndices || entry.HasTypeField("m_GlobalKeywordIndices"),
                HasAdditionalBlobFlag = options.HasAdditionalBlobFlag || entry.HasTypeField("m_IsAdditionalBlob"),
                HasProgramHash = options.HasProgramHash || entry.HasTypeField("m_ProgramHash"),
                HasInstancedStructuredBuffers = options.HasInstancedStructuredBuffers || entry.HasTypeField("m_InstancedStructuredBuffers"),
                HasDescriptorSetParams = options.HasDescriptorSetParams || entry.HasTypeField("m_DescriptorSetParams"),
                HasExtraInstancingVariantFlags = options.HasExtraInstancingVariantFlags || entry.HasTypeField("m_HasSRPInstancingVariant"),
                HasDifferentMaterialCbKeywordNames = options.HasDifferentMaterialCbKeywordNames || entry.HasTypeField("m_DifferentMaterialCbKeywordNames"),
                HasShaderLodStreaming = options.HasShaderLodStreaming || entry.HasTypeField("m_EnableShaderLODStreaming") || entry.HasTypeField("subShaderBlobs"),
                HasCompressionType = options.HasCompressionType || entry.HasTypeField("m_CompressionType"),
                HasTextureRegisterSpace = options.HasTextureRegisterSpace || entry.HasTypeField("m_RegisterSpace"),
                HasSamplerSpace = options.HasSamplerSpace || entry.HasTypeField("m_SamplerSpace"),
                HasBufferRegisterSpace = options.HasBufferRegisterSpace || entry.HasTypeField("m_BindCount"),
                HasMultiDrawVariant = options.HasMultiDrawVariant || entry.HasTypeField("m_HasMultiDrawVariant"),
                HasPlatformInfos = options.HasPlatformInfos || entry.HasTypeField("m_PlatformInfos"),
                HasExternalBlobPrefix = options.HasExternalBlobPrefix ||
                    entry.HasTypeField("m_UseExternalBlobs") || entry.HasTypeField("m_SubShaderBinaryDataLODs"),
                HasCompressedProgramMetadata = options.HasCompressedProgramMetadata ||
                    entry.HasTypeField("compressDictionaries"),
            };
        }
        return options;
    }

    internal static string ReadObjectName(IRandomAccessSource source, UnityVersion version,
        bool bigEndian, int targetPlatform, uint serializedFileVersion = 22,
        ShaderReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new ShaderReadOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(options.OpaqueFooterSize);
        // Read-ahead could touch script/compressedBlob, even on a small object. This cursor
        // reads only counts/string lengths and the name; all other metadata is skipped.
        var reader = new ShaderReader(source, version, bigEndian, options, cancellationToken, bufferSize: 0);
        if (targetPlatform == -2)
            reader.Skip(4 + 2 * (serializedFileVersion >= 14 ? 12 : 8));
        var name = reader.String();
        cancellationToken.ThrowIfCancellationRequested();
        if (!version.AtLeast(5, 5)) return name;
        var parsedName = reader.ParsedFormName();
        cancellationToken.ThrowIfCancellationRequested();
        return string.IsNullOrEmpty(parsedName) ? name : parsedName;
    }

    internal static ShaderView ReadObject(IRandomAccessSource source, UnityVersion version,
        bool bigEndian, int targetPlatform, uint serializedFileVersion = 22,
        ShaderReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= new ShaderReadOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(options.OpaqueFooterSize);
        var reader = new ShaderReader(source, version, bigEndian, options, cancellationToken);
        if (targetPlatform == -2)
        {
            // Object + EditorExtension precede NamedObject in editor-target payloads.
            reader.Skip(4 + 2 * (serializedFileVersion >= 14 ? 12 : 8));
        }
        var name = reader.String();

        if (!version.AtLeast(5, 5))
        {
            var script = ReadBlob(reader, source, "script");
            var path = reader.String();
            var blob = source.Slice(0, 0);
            ShaderPlatformInfo[] platforms = [];
            if (version.AtLeast(5, 3))
            {
                var size = reader.UInt();
                blob = ReadBlob(reader, source, "legacy subprogram blob", align: false);
                if (size != 0 || blob.Length != 0)
                    platforms = [new(ShaderCompilerPlatform.None, [new(0, (uint)blob.Length, size)])];
            }
            return new(source, version, options, name, null, script, path, blob, platforms, reader.Position, [], null, null, null, null, bigEndian);
        }

        var parsed = reader.ParsedForm();
        ShaderSubShaderBlob[] lodBlobs = [];
        if (options.HasShaderLodStreaming)
        {
            reader.Bool(); // m_EnableShaderLODStreaming
            reader.Align();
            var count = reader.Count("subshader blobs", 4);
            lodBlobs = new ShaderSubShaderBlob[count];
            for (var i = 0; i < lodBlobs.Length; i++) lodBlobs[i] = reader.SubShaderBlob();
        }
        if (options.HasExternalBlobPrefix)
        {
            reader.Bool(); // m_UseExternalBlobs
            reader.Align();
            reader.SkipArray("subshader binary LODs", 4, align: true);
        }
        // A streaming-layout shader inserts one subprogram table per platform and a streaming
        // reference before the legacy platform/tables tail. Both layouts are explicit; the
        // streaming one is accepted only when its structure and platform count validate exactly,
        // otherwise the reader rewinds and reads the legacy tail below (older assets).
        var tailStart = reader.Position;
        StreamingProgramBlob? streamingBlob = null;
        IReadOnlyList<byte[]>? streamingTables = null;
        uint[]? platformIds = null;
        if (options.HasStreamingProgramBlob)
        {
            try
            {
                if (TryReadStreamingProgramBlobTail(reader, out var candidate, out var tables))
                {
                    var ids = reader.UInts("platforms");
                    if (candidate.PlatformCount == ids.Length)
                    {
                        streamingBlob = candidate;
                        streamingTables = tables;
                        platformIds = ids;
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or EndOfStreamException)
            {
                // Not the streaming layout; the legacy tail below reports any real damage.
            }
            if (platformIds is null) reader.Seek(tailStart);
        }
        platformIds ??= reader.UInts("platforms");
        IRandomAccessSource compressedBlob;
        ShaderPlatformInfo[] platformInfo;
        IReadOnlyList<ShaderPlatformInfoTable> platformTables = [];
        IRandomAccessSource[] compressedProgramDictionaries = [];
        ShaderProgramBlobCompression[] compressedProgramCodecs = [];
        if (options.HasPlatformInfos)
        {
            var tableCount = reader.Count("platform info tables", 16);
            if (tableCount != platformIds.Length)
                throw new InvalidDataException(
                    $"Shader '{parsed.Name}' declares {platformIds.Length} platforms but {tableCount} platform-info records.");
            var tables = new ShaderPlatformInfoTable[tableCount];
            for (var i = 0; i < tables.Length; i++) tables[i] = reader.PlatformInfoTable();
            platformTables = tables;
            compressedBlob = source.Slice(0, 0);
            platformInfo = new ShaderPlatformInfo[platformIds.Length];
            for (var i = 0; i < platformInfo.Length; i++)
            {
                var table = tables[i];
                var count = table.SubProgramCodeOffsets.Count;
                if (table.SubProgramCodeCompressedLengths.Count != count ||
                    table.SubProgramCodeDecompressedLengths.Count != count)
                    throw new InvalidDataException(
                        $"Shader '{parsed.Name}' platform {i} code offset/length tables differ.");
                var segments = new ShaderSegment[count];
                for (var j = 0; j < segments.Length; j++)
                    segments[j] = new(table.SubProgramCodeOffsets[j],
                        table.SubProgramCodeCompressedLengths[j], table.SubProgramCodeDecompressedLengths[j]);
                platformInfo[i] = new((ShaderCompilerPlatform)platformIds[i], segments, table.CompressedCodeBlob);
            }
        }
        else
        {
            var offsets = ReadTable(reader, version, "offsets");
            var compressed = ReadTable(reader, version, "compressed lengths");
            var decompressed = ReadTable(reader, version, "decompressed lengths");
            compressedBlob = ReadBlob(reader, source, "compressed blob");
            if (options.BlobDataBlocksAfterSentinel && compressedBlob.Length >= 4)
            {
                Span<byte> marker = stackalloc byte[4];
                compressedBlob.ReadExactly(0, marker);
                if (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(marker) == -1)
                    compressedBlob = ReadBlob(reader, source, "blob data blocks");
            }
            if (options.HasCompressedProgramMetadata)
            {
                var (dictionaries, codecs) = ReadCompressedProgramMetadata(reader, platformIds.Length);
                compressedProgramDictionaries = dictionaries;
                compressedProgramCodecs = codecs;
            }
            if (offsets.Length == 0 && compressed.Length == 0 && decompressed.Length == 0 &&
                compressedBlob.Length == 0 && lodBlobs.Length != 0)
            {
                // LOD-streaming shaders move every bytecode table into the per-LOD blob records.
                // LOD 0 is the highest-quality stream; fall back to the first declared record.
                var selected = lodBlobs.FirstOrDefault(static blob => blob.Lod == 0) ?? lodBlobs[0];
                offsets = selected.Offsets;
                compressed = selected.CompressedLengths;
                decompressed = selected.DecompressedLengths;
                // A streaming shader keeps the per-LOD tables but stores the bytes in the external
                // .resS; the record's inline marker is not program code. The external lease is
                // attached by Read(entry) once the owning file resolves the path.
                compressedBlob = streamingBlob is not null ? source.Slice(0, 0) : selected.Blob;
            }
            if (platformIds.Length != offsets.Length || platformIds.Length != compressed.Length ||
                platformIds.Length != decompressed.Length)
                throw new InvalidDataException($"Shader '{parsed.Name}' platform/segment table lengths differ at 0x{reader.Position:X}.");
            var blobLength = streamingBlob?.Size ?? compressedBlob.Length;
            platformInfo = new ShaderPlatformInfo[platformIds.Length];
            for (var i = 0; i < platformInfo.Length; i++)
            {
                if (offsets[i].Length != compressed[i].Length || offsets[i].Length != decompressed[i].Length)
                    throw new InvalidDataException($"Shader '{parsed.Name}' segment table {i} lengths differ.");
                var segments = new ShaderSegment[offsets[i].Length];
                for (var j = 0; j < segments.Length; j++)
                {
                    var size = options.UncompressedBlob ? decompressed[i][j] : compressed[i][j];
                    SourceGuard.ValidateRange(offsets[i][j], size, blobLength);
                    segments[j] = new(offsets[i][j], compressed[i][j], decompressed[i][j]);
                }
                platformInfo[i] = new((ShaderCompilerPlatform)platformIds[i], segments);
            }
        }
        IRandomAccessSource? opaqueFooter = null;
        IRandomAccessSource? assetGuid = null;
        long? assetLocalIdentifier = null;
        if (options.OpaqueFooterSize != 0)
        {
            // This is a physical layout declaration, not a size budget or a catch-all remainder skip.
            if (reader.Remaining != options.OpaqueFooterSize)
                throw new InvalidDataException($"Shader '{parsed.Name}' alternate footer at 0x{reader.Position:X} has {reader.Remaining} bytes; its layout declares {options.OpaqueFooterSize}.");
            opaqueFooter = source.Slice(reader.Position, options.OpaqueFooterSize);
            reader.Skip(options.OpaqueFooterSize);
        }
        else
        {
            if (reader.HasStageCounts) reader.SkipArray("stage counts", 4);
            if (options.HasCompressionType) reader.Int(); // m_CompressionType
            var pointerSize = serializedFileVersion >= 14 ? 12 : 8;
            reader.SkipArray("shader dependencies", pointerSize);
            if (version.AtLeast(2018))
            {
                var textureStride = options.HasPointerOnlyNonModifiableTextures ? pointerSize : 4 + pointerSize;
                var textures = reader.Count("non-modifiable textures", textureStride);
                for (var i = 0; i < textures; i++)
                {
                    if (!options.HasPointerOnlyNonModifiableTextures) reader.String();
                    reader.Skip(pointerSize);
                }
            }
            reader.Bool(); // m_ShaderIsBaked
            reader.Align();
            if (options.HasTrailingShaderInt) reader.Int();
            if (options.HasAssetReferenceFooter ?? version.AtLeast(6000, 5))
            {
                if (reader.Remaining != 24) throw new InvalidDataException("Shader asset-reference footer does not contain GUID[16] and Int64 identifier.");
                assetGuid = source.Slice(reader.Position, 16); reader.Skip(16);
                assetLocalIdentifier = reader.Long();
            }
        }

        return new(source, version, options, string.IsNullOrEmpty(parsed.Name) ? name : parsed.Name,
            parsed, null, null, compressedBlob, platformInfo, reader.Position, lodBlobs, opaqueFooter, assetGuid, assetLocalIdentifier,
            platformTables, bigEndian, streamingBlob?.Path, streamingBlob?.Offset ?? 0,
            streamingBlob?.Size ?? 0, streamingTables, compressedProgramDictionaries, compressedProgramCodecs);
    }

    /// <summary>
    /// Consumes the compression-metadata collections that precede the stage counts in the flat
    /// tail and captures what the program segments need to decode. Each inner array is
    /// length-prefixed and 4-byte aligned, matching the TypeTree's alignment flags:
    /// per-platform dictionaries, per-platform masks, one codec byte per platform, and one
    /// 16-byte hash per compressed blob. Non-empty masks are rejected because their per-segment
    /// meaning is not implemented; no sample declares one.
    /// </summary>
    private static (IRandomAccessSource[] Dictionaries, ShaderProgramBlobCompression[] Codecs)
        ReadCompressedProgramMetadata(ShaderReader reader, int platformCount)
    {
        var dictionaries = new IRandomAccessSource[platformCount];
        var dictionaryCount = reader.Count("compress dictionaries", 4);
        if (dictionaryCount != platformCount)
            throw new InvalidDataException(
                $"Shader declares {dictionaryCount} compression dictionaries for {platformCount} platforms.");
        for (var i = 0; i < dictionaryCount; i++)
        {
            var length = reader.Count("compress dictionary", 1);
            dictionaries[i] = reader.ReadSlice(length);
            reader.Align();
        }
        var maskCount = reader.Count("compress masks", 4);
        if (maskCount != platformCount)
            throw new InvalidDataException(
                $"Shader declares {maskCount} compression masks for {platformCount} platforms.");
        for (var i = 0; i < maskCount; i++)
        {
            var count = reader.Count("compress mask", 8);
            if (count != 0)
                throw new NotSupportedException(
                    "Shader compression masks are not implemented; use Export/Raw to preserve the program bytes.");
            reader.Skip((long)count * 8);
            reader.Align();
        }
        var codecCount = reader.Count("compress codecs", 1);
        if (codecCount != platformCount)
            throw new InvalidDataException(
                $"Shader declares {codecCount} compression codecs for {platformCount} platforms.");
        var codecs = new ShaderProgramBlobCompression[platformCount];
        for (var i = 0; i < codecs.Length; i++)
        {
            var value = unchecked((sbyte)reader.Byte());
            codecs[i] = value switch
            {
                (sbyte)ShaderProgramBlobCompression.Lz4 => ShaderProgramBlobCompression.Lz4,
                (sbyte)ShaderProgramBlobCompression.Zstd => ShaderProgramBlobCompression.Zstd,
                _ => throw new NotSupportedException(
                    $"Shader compression codec {value} is not implemented; use Export/Raw to preserve the program bytes."),
            };
        }
        reader.Align();
        reader.SkipArray("compressed content hashes", 16, align: true);
        return (dictionaries, codecs);
    }

    /// <summary>
    /// Reads the streaming tail prefix: one length-prefixed subprogram table per platform and
    /// a streaming reference to the external program blob. Structural failures return false so the
    /// caller can rewind and use the pre-update tail; this is a named layout attempt, not an
    /// offset search.
    /// </summary>
    private static bool TryReadStreamingProgramBlobTail(ShaderReader reader, out StreamingProgramBlob blob,
        out IReadOnlyList<byte[]> tables)
    {
        blob = null!;
        tables = [];
        var count = reader.Int();
        if (count <= 0 || count > reader.Remaining / 8) return false;
        var raw = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            var length = reader.Count("subshader program tables", 1);
            if (length < 4) return false;
            var table = new byte[length];
            reader.ReadExactly(table);
            if (!IsProgramTable(table, reader.Order)) return false;
            raw[i] = table;
        }
        var offset = reader.Long();
        var size = reader.UInt();
        var path = reader.String();
        if (offset < 0 || size == 0 || string.IsNullOrWhiteSpace(path) ||
            path.AsSpan().IndexOfAny('\0', '\r', '\n') >= 0) return false;
        blob = new(count, path, offset, size);
        tables = raw;
        return true;
    }

    /// <summary>
    /// A streaming subprogram table is a count followed by 12-byte entries. Requiring the exact
    /// table length rejects a legacy tail being misread as the streaming prefix.
    /// </summary>
    private static bool IsProgramTable(byte[] table, ByteOrder order)
    {
        var count = order == ByteOrder.LittleEndian
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(table)
            : System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(table);
        return count >= 0 && (long)count * 12 + 4 == table.Length;
    }

    private static uint[][] ReadTable(ShaderReader reader, UnityVersion version, string field)
    {
        if (version.AtLeast(2019, 3)) return reader.UIntArrays(field);
        var values = reader.UInts(field);
        var result = new uint[values.Length][];
        for (var i = 0; i < values.Length; i++) result[i] = [values[i]];
        return result;
    }

    private static IRandomAccessSource ReadBlob(ShaderReader reader, IRandomAccessSource source,
        string field, bool align = true)
    {
        var length = reader.Count(field);
        var data = source.Slice(reader.Position, length);
        reader.Skip(length);
        if (align) reader.Align();
        return data;
    }

    /// <summary>Exports ShaderLab text and embedded GPU programs through the supplied backend.</summary>
    public void ExportText(string path, IShaderProgramDisassembler? disassembler = null,
        TempCache? cache = null, DiagnosticBag? diagnostics = null,
        long? objectPathId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var ownedCache = cache is null ? new TempCache() : null;
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), 1 << 16) { NewLine = "\n" };
        WriteText(writer, disassembler, cache ?? ownedCache!, diagnostics, objectPathId, cancellationToken);
    }

    public void WriteText(TextWriter writer, IShaderProgramDisassembler? disassembler = null,
        TempCache? cache = null, DiagnosticBag? diagnostics = null,
        long? objectPathId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        using var ownedCache = cache is null ? new TempCache() : null;
        new ShaderTextWriter(this, disassembler, cache ?? ownedCache!,
            diagnostics, objectPathId, cancellationToken).Write(writer);
    }

    /// <summary>Copies embedded script bytes, without substituting legacy GpuProgramIndex markers.</summary>
    public void ExportScript(string path)
    {
        if (_script is null) throw new NotSupportedException($"Shader '{Name}' has no embedded script.");
        using var output = File.Create(path);
        _script.CopyTo(output);
    }

    public long ExportRaw(string path, CancellationToken cancellationToken = default)
    {
        using var output = File.Create(path);
        _objectSource.CopyTo(output, cancellationToken);
        return output.Length;
    }
}



