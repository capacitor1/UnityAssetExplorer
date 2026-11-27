namespace UnityAssetExplorer.Core.Assets.Shader;

internal sealed partial class ShaderReader
{
    /// <summary>Skips the ShaderLab metadata to m_ParsedForm.m_Name without building its object graph.</summary>
    internal string ParsedFormName()
    {
        var properties = Count("properties", 40);
        for (var i = 0; i < properties; i++)
        {
            SkipString(); // name
            SkipString(); // description
            SkipStrings("attributes");
            Skip(4 + 4 + 16); // type, flags, default vector
            SkipString(); // default texture
            Skip(4); // texture dimension
        }

        var subShaders = Count("subshaders", 12);
        for (var i = 0; i < subShaders; i++)
        {
            var passes = Count("passes", 16);
            for (var p = 0; p < passes; p++) SkipPass();
            SkipTags();
            Skip(4); // LOD
        }

        if (_version.AtLeast(2021, 2))
        {
            SkipStrings("keyword names");
            if (_options.HasDifferentMaterialCbKeywordNames) SkipStrings("different material cb keyword names");
            SkipArray("keyword flags", 1, align: true);
        }
        return String();
    }

    private void SkipString()
    {
        Skip(Count("string bytes"));
        Align();
    }

    private void SkipStrings(string field)
    {
        var count = Count(field, 4);
        for (var i = 0; i < count; i++) SkipString();
    }

    private void SkipTags()
    {
        var count = Count("tags", 8);
        for (var i = 0; i < count; i++) { SkipString(); SkipString(); }
    }

    private void SkipPass()
    {
        PassEditorData();
        var indices = Count("name indices", 8);
        for (var i = 0; i < indices; i++) { SkipString(); Skip(4); }
        PassType(); // Preserve the full reader's pass-type validation.
        SkipState();
        Skip(4); // program mask
        var programCount = _version.AtLeast(2019, 3) ? 6 : 5;
        for (var i = 0; i < programCount; i++) SkipProgram();
        Skip(_version.AtLeast(2018) ? 2 : 1); // instancing/procedural variants
        if (_options.HasExtraInstancingVariantFlags) Skip(2); // SRP/HGECS instancing variants
        if (_options.HasMultiDrawVariant) Skip(1);
        Align();
        SkipString(); // use name
        SkipString(); // pass name
        SkipString(); // texture name
        SkipTags();
        if (_options.HasPassKeywordStateMask)
            SkipArray("pass keyword state mask", 2, align: true);
        if (_version.Major == 2021 && _version.Minor >= 2)
            SkipArray("pass keyword mask", 2, align: true);
        Skip(_options.PassTrailerSize);
    }

    private void SkipValues(int count)
    {
        for (var i = 0; i < count; i++) { Skip(4); SkipString(); }
    }

    private void SkipState()
    {
        SkipString();
        SkipValues(8 * 7); // render-target blend states
        Skip(1); // separate blend
        Align();
        if (_version.AtLeast(2017, 2)) SkipValues(1); // z clip
        SkipValues(3); // z test, z write, cull
        if (_version.AtLeast(2020)) SkipValues(1); // conservative
        SkipValues(3); // offsets and alpha to mask
        SkipValues(3 * 4); // stencil, front, back
        SkipValues(3); // stencil masks/reference
        SkipValues(3); // fog start, end, density
        SkipValues(4); // fog color components, each with its own binding name
        SkipString(); // fog color binding name
        Skip(8); // fog mode, GPU program id
        SkipTags();
        Skip(5); // LOD, lighting
        Align();
    }

    private void SkipProgram()
    {
        var subPrograms = Count("subprograms", 16);
        for (var i = 0; i < subPrograms; i++)
        {
            Skip(4); // blob index
            if (_options.HasAdditionalBlobFlag) { Skip(1); Align(); }
            if (_options.HasProgramHash) Skip(20);
            SkipArray("bind channels", 2, align: true);
            Skip(4); // source map
            if ((_version.AtLeast(2019) && !_version.AtLeast(2021, 2)) || _options.SplitKeywordIndices)
            {
                SkipArray("keyword indices", 2, align: true);
                SkipArray("keyword indices", 2, align: true);
            }
            else SkipArray("keyword indices", 2, align: _version.AtLeast(2017));
            Skip(2); // hardware tier, GPU program type
            Align();
            Parameters(HasParameters || _version.AtLeast(2017));
            if (_version.AtLeast(2017, 2)) Skip(_version.AtLeast(2021) ? 8 : 4);
            if (_options.HasInstancedStructuredBuffers)
            {
                var buffers = Count("instanced buffers", 16);
                for (var b = 0; b < buffers; b++) ConstantBuffer();
            }
            Skip(_options.SubProgramTrailerSize);
        }

        if (HasPlayerPrograms)
        {
            var variants = Count("player variants", 4);
            for (var i = 0; i < variants; i++)
            {
                var players = Count("player programs", 17);
                for (var j = 0; j < players; j++)
                {
                    Skip(4); // blob index
                    SkipArray("keyword indices", 2, align: true);
                    Skip(8 + 1); // requirements, GPU program type
                    Align();
                }
            }
            var parameterArrays = Count("parameter blob arrays", 4);
            for (var i = 0; i < parameterArrays; i++) SkipArray("parameter blob indices", 4);
        }
        if (HasParameters) Parameters(true);
        if (_version.AtLeast(2022, 1)) SkipArray("program keyword mask", 2, align: true);
    }
}
