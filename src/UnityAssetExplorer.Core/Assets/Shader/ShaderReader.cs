// Field order/version gates adapted from AnimeStudio/Classes/Shader.cs (MIT).
// Parameter arrays are validated and skipped: text export only needs their program references.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Shader;

internal sealed partial class ShaderReader
{
    private readonly SourceCursor _cursor;
    private readonly UnityVersion _version;
    private readonly ShaderReadOptions _options;
    private readonly CancellationToken _cancellationToken;

    internal ShaderReader(IRandomAccessSource source, UnityVersion version, bool bigEndian,
        ShaderReadOptions options, CancellationToken cancellationToken, int bufferSize = 16 << 10)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.SubProgramTrailerSize);
        ArgumentOutOfRangeException.ThrowIfNegative(options.PassTrailerSize);
        _cursor = new SourceCursor(source, 0, source.Length,
            bigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian,
            bufferSize: (int)Math.Min(source.Length, bufferSize), cancellationToken: cancellationToken);
        _version = version;
        _options = options;
        _cancellationToken = cancellationToken;
    }

    internal long Position => _cursor.Position;
    internal long Remaining => _cursor.Remaining;
    internal ByteOrder Order => _cursor.Order;
    internal void Seek(long position) => _cursor.Position = position;
    internal long Long() => _cursor.ReadInt64();
    internal int Int() => _cursor.ReadInt32();
    internal uint UInt() => _cursor.ReadUInt32();
    internal float Float() => _cursor.ReadSingle();
    internal bool Bool() => _cursor.ReadBoolean();
    internal sbyte SByte() => unchecked((sbyte)_cursor.ReadByte());
    internal void Align() => _cursor.Align(4);
    internal void Skip(long bytes) => _cursor.Skip(bytes);
    internal void ReadExactly(Span<byte> destination) => _cursor.ReadExactly(destination);
    internal string String() => _cursor.ReadAlignedString();
    private ShaderFloatValue Value() => new(Float(), String());
    private ShaderVector Vector() => new(Float(), Float(), Float(), Float());

    internal int Count(string field, int minimumBytes = 1)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var count = Int();
        if (count < 0 || count > Remaining / minimumBytes)
        {
            throw new InvalidDataException($"Shader {field} count {count} at 0x{Position - 4:X} exceeds the remaining data.");
        }
        return count;
    }

    internal string[] Strings(string field)
    {
        var values = new string[Count(field, 4)];
        for (var i = 0; i < values.Length; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            values[i] = String();
        }
        return values;
    }

    internal byte Byte() => _cursor.ReadByte();

    internal IRandomAccessSource ReadSlice(long length) => _cursor.ReadSlice(length);

    internal uint[] UInts(string field)
    {
        var values = new uint[Count(field, 4)];
        for (var i = 0; i < values.Length; i++) values[i] = UInt();
        return values;
    }

    internal ulong[] ULongs(string field)
    {
        var values = new ulong[Count(field, 8)];
        for (var i = 0; i < values.Length; i++) { _cancellationToken.ThrowIfCancellationRequested(); values[i] = _cursor.ReadUInt64(); }
        return values;
    }

    internal uint[][] UIntArrays(string field)
    {
        var values = new uint[Count(field, 4)][];
        for (var i = 0; i < values.Length; i++) values[i] = UInts(field);
        return values;
    }

    private ushort[] Keywords(bool align = true)
    {
        var values = new ushort[Count("keyword indices", 2)];
        for (var i = 0; i < values.Length; i++) values[i] = _cursor.ReadUInt16();
        if (align) Align();
        return values;
    }

    internal void SkipArray(string field, int itemSize, bool align = false)
    {
        Skip((long)Count(field, itemSize) * itemSize);
        if (align) Align();
    }

    private KeyValuePair<string, string>[] Tags()
    {
        var tags = new KeyValuePair<string, string>[Count("tags", 8)];
        for (var i = 0; i < tags.Length; i++) tags[i] = new(String(), String());
        return tags;
    }

    internal ShaderSubShaderBlob SubShaderBlob()
    {
        var lod = Int();
        var blob = ReadBlob("subshader blob");
        var offsets = ReadTable("subshader offsets");
        var compressed = ReadTable("subshader compressed lengths");
        var decompressed = ReadTable("subshader decompressed lengths");
        return new(lod, blob, offsets, compressed, decompressed);
    }

    internal ShaderPlatformInfoTable PlatformInfoTable()
    {
        var infoOffsets = UInts("platform subprogram info offsets");
        var infoLengths = UInts("platform subprogram info lengths");
        var infoBlob = ReadBlob("platform subprogram info blob");
        var dictionary = ReadBlob("platform compress dictionary");
        Align();
        var codeOffsets = UInts("platform subprogram code offsets");
        var compressedLengths = UInts("platform subprogram compressed lengths");
        var decompressedLengths = UInts("platform subprogram decompressed lengths");
        var mask = ULongs("platform compress mask");
        var codeBlob = ReadBlob("platform compressed code blob");
        Align();
        return new(infoOffsets, infoLengths, infoBlob, dictionary, codeOffsets, compressedLengths,
            decompressedLengths, mask, codeBlob);
    }

    private uint[][] ReadTable(string field)
    {
        if (_version.AtLeast(2019, 3)) return UIntArrays(field);
        var values = UInts(field);
        var result = new uint[values.Length][];
        for (var i = 0; i < values.Length; i++) result[i] = [values[i]];
        return result;
    }

    private IRandomAccessSource ReadBlob(string field, bool align = true)
    {
        var length = Count(field);
        var data = _cursor.ReadSlice(length);
        if (align) Align();
        return data;
    }

    internal ShaderParsedForm ParsedForm()
    {
        var properties = new ShaderProperty[Count("properties", 40)];
        for (var i = 0; i < properties.Length; i++)
        {
            var name = String();
            var description = String();
            var attributes = Strings("attributes");
            var type = (ShaderPropertyType)Int();
            var flags = (ShaderPropertyFlags)UInt();
            properties[i] = new(name, description, attributes, type, flags, Vector(), String(), Int());
        }
        var subShaders = new ShaderSubShader[Count("subshaders", 12)];
        for (var i = 0; i < subShaders.Length; i++)
        {
            var passes = new ShaderPass[Count("passes", 16)];
            for (var p = 0; p < passes.Length; p++) passes[p] = Pass();
            subShaders[i] = new(passes, Tags(), Int());
        }

        string[] keywordNames = [];
        if (_version.AtLeast(2021, 2))
        {
            keywordNames = Strings("keyword names");
            if (_options.HasDifferentMaterialCbKeywordNames)
                Strings("different material cb keyword names");
            SkipArray("keyword flags", 1, align: true);
        }
        var shaderName = String();
        var customEditor = String();
        var fallback = String();
        var dependencies = Count("dependencies", 8);
        for (var i = 0; i < dependencies; i++) { String(); String(); }
        if (_version.AtLeast(2021))
        {
            var editors = Count("pipeline editors", 8);
            for (var i = 0; i < editors; i++) { String(); String(); }
        }
        Bool(); // m_DisableNoSubshadersMessage
        Align();
        return new(properties, subShaders, keywordNames, shaderName, customEditor, fallback);
    }

    private ShaderPass Pass()
    {
        PassEditorData();
        var indices = Count("name indices", 8);
        for (var i = 0; i < indices; i++) { String(); Int(); }
        var type = PassType();
        var state = State();
        UInt(); // m_ProgramMask
        var programs = new ShaderProgramInfo[_version.AtLeast(2019, 3) ? 6 : 5];
        for (var i = 0; i < programs.Length; i++)
        {
            programs[i] = Program();
        }
        Bool(); // m_HasInstancingVariant
        if (_version.AtLeast(2018)) Bool();
        if (_options.HasExtraInstancingVariantFlags)
        {
            Bool(); // m_HasSRPInstancingVariant
            Bool(); // m_HasHGECSInstancingVariant
        }
        if (_options.HasMultiDrawVariant) Bool(); // m_HasMultiDrawVariant
        Align();
        var useName = String();
        var name = String();
        var textureName = String();
        var tags = Tags();
        if (_options.HasPassKeywordStateMask)
            SkipArray("pass keyword state mask", 2, align: true);
        if (_version.Major == 2021 && _version.Minor >= 2)
            SkipArray("pass keyword mask", 2, align: true);
        var trailer = _options.PassTrailerSize == 0 ? null : _cursor.ReadSlice(_options.PassTrailerSize);
        return new(type, state, programs, useName, name, textureName, tags) { MetadataTrailer = trailer };
    }

    private void PassEditorData()
    {
        // Player metadata in the 2023.2/6000 samples strips these editor-only arrays.
        // TypeTree is authoritative when available; the explicit capability handles older variants.
        if (_options.HasPassEditorData ?? (_version.AtLeast(2020, 2) && !_version.AtLeast(2023, 2)))
        {
            SkipArray("editor hashes", 16, align: true);
            SkipArray("pass platforms", 1, align: true);
            if (!_version.AtLeast(2021, 2))
            {
                SkipArray("local keyword mask", 2, align: true);
                SkipArray("global keyword mask", 2, align: true);
            }
        }
    }

    private ShaderPassType PassType()
    {
        var type = (ShaderPassType)Int();
        if (type is < ShaderPassType.Normal or > ShaderPassType.Grab)
            throw new InvalidDataException($"Shader pass type {(int)type} at 0x{Position - 4:X} is invalid.");
        return type;
    }

    private ShaderRenderState State()
    {
        var name = String();
        var blend = new ShaderBlendState[8];
        for (var i = 0; i < blend.Length; i++)
            blend[i] = new(Value(), Value(), Value(), Value(), Value(), Value(), Value());
        var separate = Bool();
        Align();
        var zClip = _version.AtLeast(2017, 2) ? Value() : new ShaderFloatValue(1, string.Empty);
        var zTest = Value();
        var zWrite = Value();
        var cull = Value();
        var conservative = _version.AtLeast(2020) ? Value() : new ShaderFloatValue(0, string.Empty);
        var offsetFactor = Value();
        var offsetUnits = Value();
        var alphaToMask = Value();
        var stencil = Stencil();
        var stencilFront = Stencil();
        var stencilBack = Stencil();
        var readMask = Value();
        var writeMask = Value();
        var reference = Value();
        var fogStart = Value();
        var fogEnd = Value();
        var fogDensity = Value();
        var fog = new ShaderVector(Value().Value, Value().Value, Value().Value, Value().Value);
        String(); // fogColor.name
        var fogMode = Int();
        var programId = Int();
        var tags = Tags();
        var lod = Int();
        var lighting = Bool();
        Align();
        return new ShaderRenderState
        {
            Name = name, Blend = blend, SeparateBlend = separate, ZClip = zClip, ZTest = zTest,
            ZWrite = zWrite, Cull = cull, Conservative = conservative, OffsetFactor = offsetFactor,
            OffsetUnits = offsetUnits, AlphaToMask = alphaToMask, Stencil = stencil,
            StencilFront = stencilFront, StencilBack = stencilBack, StencilReadMask = readMask,
            StencilWriteMask = writeMask, StencilReference = reference, FogStart = fogStart,
            FogEnd = fogEnd, FogDensity = fogDensity, FogColor = fog, FogMode = fogMode,
            GpuProgramId = programId, Tags = tags, Lod = lod, Lighting = lighting,
        };
    }

    private ShaderStencilState Stencil() => new(Value(), Value(), Value(), Value());

    private bool AtPatch(int major, int minor, int patch)
        => _version.Major > major || (_version.Major == major &&
           (_version.Minor > minor || (_version.Minor == minor && _version.Patch >= patch)));

    private bool HasParameters => (_version.Major == 2020 && AtPatch(2020, 3, 2)) || AtPatch(2021, 1, 1);
    private bool HasPartialBuffer => (_version.Major == 2020 && AtPatch(2020, 3, 2)) || AtPatch(2021, 1, 4);
    private bool HasPlayerPrograms => _options.HasPlayerSubPrograms ??
        ((_version.Major == 2021 && AtPatch(2021, 3, 10)) || AtPatch(2022, 1, 13));
    internal bool HasStageCounts => _options.HasStageCounts ??
        ((_version.Major == 2021 && AtPatch(2021, 3, 12)) || AtPatch(2022, 1, 21));

    private ShaderProgramInfo Program()
    {
        var subPrograms = new ShaderSubProgramReference[Count("subprograms", 16)];
        for (var i = 0; i < subPrograms.Length; i++)
        {
            var blob = UInt();
            if (_options.HasAdditionalBlobFlag) { Bool(); Align(); }
            if (_options.HasProgramHash) Skip(20);
            SkipArray("bind channels", 2, align: true);
            UInt(); // m_SourceMap
            ushort[] keywords;
            if ((_version.AtLeast(2019) && !_version.AtLeast(2021, 2)) || _options.SplitKeywordIndices)
            {
                Keywords();
                keywords = Keywords();
            }
            else keywords = Keywords(_version.AtLeast(2017));
            var tier = SByte();
            var programType = (ShaderGpuProgramType)SByte();
            Align();
            Parameters(HasParameters || _version.AtLeast(2017));
            if (_version.AtLeast(2017, 2)) Skip(_version.AtLeast(2021) ? 8 : 4);
            if (_options.HasInstancedStructuredBuffers)
            {
                var buffers = Count("instanced buffers", 16);
                for (var b = 0; b < buffers; b++) ConstantBuffer();
            }
            var trailer = _options.SubProgramTrailerSize == 0 ? null : _cursor.ReadSlice(_options.SubProgramTrailerSize);
            subPrograms[i] = new(blob, programType, tier, keywords) { MetadataTrailer = trailer };
        }

        ShaderSubProgramReference[][] players = [];
        if (HasPlayerPrograms)
        {
            players = new ShaderSubProgramReference[Count("player variants", 4)][];
            for (var i = 0; i < players.Length; i++)
            {
                players[i] = new ShaderSubProgramReference[Count("player programs", 17)];
                for (var j = 0; j < players[i].Length; j++)
                {
                    var blob = UInt();
                    var keywords = Keywords();
                    Skip(8); // m_ShaderRequirements
                    var programType = (ShaderGpuProgramType)SByte();
                    Align();
                    players[i][j] = new(blob, programType, 0, keywords);
                }
            }
            var parameterArrays = Count("parameter blob arrays", 4);
            for (var i = 0; i < parameterArrays; i++) SkipArray("parameter blob indices", 4);
        }
        if (HasParameters) Parameters(true);
        if (_version.AtLeast(2022, 1)) SkipArray("program keyword mask", 2, align: true);
        return new(subPrograms, players);
    }

    private void Parameters(bool hasSamplers)
    {
        SkipArray("vector parameters", 16);
        SkipArray("matrix parameters", 16);
        var textureStride = 16 + (_options.HasTextureRegisterSpace ? 8 : 0) + (_options.HasSamplerSpace ? 4 : 0);
        SkipArray("texture parameters", textureStride);
        var bufferSize = (_version.AtLeast(2020) ? 12 : 8) + (_options.HasBufferRegisterSpace ? 8 : 0);
        SkipArray("buffer parameters", bufferSize);
        var count = Count("constant buffers", 16);
        for (var i = 0; i < count; i++) ConstantBuffer();
        SkipArray("constant buffer bindings", bufferSize);
        SkipArray("UAV parameters", 12);
        if (hasSamplers) SkipArray("samplers", 8);
        if (_options.HasDescriptorSetParams)
        {
            var sets = Count("descriptor sets", 16);
            for (var i = 0; i < sets; i++)
            {
                Skip(12); // m_NameIndex, m_SetId, m_MaxBindingIndex
                SkipArray("descriptor bindings", 20);
            }
        }
    }

    private void ConstantBuffer()
    {
        Int();
        SkipArray("constant matrices", 16);
        SkipArray("constant vectors", 16);
        if (_version.AtLeast(2017, 3))
        {
            var structs = Count("struct parameters", 24);
            for (var i = 0; i < structs; i++)
            {
                Skip(16);
                SkipArray("struct vectors", 16);
                SkipArray("struct matrices", 16);
            }
        }
        Int(); // m_Size
        if (HasPartialBuffer) { Bool(); Align(); }
    }
}
