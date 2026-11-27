// Render-state mapping adapted from AnimeStudio.Utility/ShaderConverter.cs (MIT).
using System.Globalization;

namespace UnityAssetExplorer.Core.Assets.Shader;

internal sealed partial class ShaderTextWriter
{
    private static bool HasName(ShaderFloatValue value) => !string.IsNullOrEmpty(value.Name) && value.Name != "<noninit>";
    private static bool Is(ShaderFloatValue value, float expected) => value.Value == expected && !HasName(value);
    private static string Value(ShaderFloatValue value) => HasName(value) ? $"[{value.Name}]" : Number(value.Value);
    private static string EnumValue(ShaderFloatValue value, string text) => HasName(value) ? $"[{value.Name}]" : text;

    private static void WriteState(TextWriter output, ShaderRenderState state)
    {
        if (state.Name.Length > 0) output.Write($"  Name {Quote(state.Name)}\n");
        if (state.Lod != 0) output.Write($"  LOD {state.Lod.ToString(CultureInfo.InvariantCulture)}\n");
        WriteTags(output, state.Tags, "  ");
        for (var i = 0; i < state.Blend.Length; i++)
        {
            var blend = state.Blend[i];
            var target = i != 0 || state.SeparateBlend ? i.ToString(CultureInfo.InvariantCulture) + " " : string.Empty;
            if (!Is(blend.Source, 1) || !Is(blend.Destination, 0) || !Is(blend.SourceAlpha, 1) || !Is(blend.DestinationAlpha, 0))
            {
                output.Write($"  Blend {target}{BlendFactor(blend.Source)} {BlendFactor(blend.Destination)}");
                if (!Is(blend.SourceAlpha, 1) || !Is(blend.DestinationAlpha, 0))
                    output.Write($", {BlendFactor(blend.SourceAlpha)} {BlendFactor(blend.DestinationAlpha)}");
                output.Write('\n');
            }
            if (!Is(blend.Operation, 0) || !Is(blend.AlphaOperation, 0))
            {
                output.Write($"  BlendOp {target}{BlendOperation(blend.Operation)}");
                if (!Is(blend.AlphaOperation, 0)) output.Write($", {BlendOperation(blend.AlphaOperation)}");
                output.Write('\n');
            }
            if (!Is(blend.ColorMask, 15))
            {
                var mask = (int)blend.ColorMask.Value;
                var text = mask == 0 ? "0" :
                    ((mask & 2) != 0 ? "R" : "") + ((mask & 4) != 0 ? "G" : "") +
                    ((mask & 8) != 0 ? "B" : "") + ((mask & 1) != 0 ? "A" : "");
                output.Write($"  ColorMask {EnumValue(blend.ColorMask, text)} {i.ToString(CultureInfo.InvariantCulture)}\n");
            }
        }
        if (!Is(state.AlphaToMask, 0)) output.Write($"  AlphaToMask {EnumValue(state.AlphaToMask, "On")}\n");
        if (!Is(state.ZClip, 1)) output.Write($"  ZClip {EnumValue(state.ZClip, "Off")}\n");
        if (!Is(state.ZTest, 4)) output.Write($"  ZTest {Compare(state.ZTest, "Off")}\n");
        if (!Is(state.ZWrite, 1)) output.Write($"  ZWrite {EnumValue(state.ZWrite, "Off")}\n");
        if (!Is(state.Cull, 2)) output.Write($"  Cull {EnumValue(state.Cull, state.Cull.Value == 0 ? "Off" : "Front")}\n");
        if (!Is(state.Conservative, 0)) output.Write($"  Conservative {EnumValue(state.Conservative, "On")}\n");
        if (!Is(state.OffsetFactor, 0) || !Is(state.OffsetUnits, 0))
            output.Write($"  Offset {Value(state.OffsetFactor)}, {Value(state.OffsetUnits)}\n");

        if (!Is(state.StencilReference, 0) || !Is(state.StencilReadMask, 255) || !Is(state.StencilWriteMask, 255) ||
            !DefaultStencil(state.Stencil) || !DefaultStencil(state.StencilFront) || !DefaultStencil(state.StencilBack))
        {
            output.Write("  Stencil {\n");
            if (!Is(state.StencilReference, 0)) output.Write($"   Ref {Value(state.StencilReference)}\n");
            if (!Is(state.StencilReadMask, 255)) output.Write($"   ReadMask {Value(state.StencilReadMask)}\n");
            if (!Is(state.StencilWriteMask, 255)) output.Write($"   WriteMask {Value(state.StencilWriteMask)}\n");
            WriteStencil(output, state.Stencil, "");
            WriteStencil(output, state.StencilFront, "Front");
            WriteStencil(output, state.StencilBack, "Back");
            output.Write("  }\n");
        }

        var fog = state.FogColor;
        if (state.FogMode != -1 || fog != default || !Is(state.FogDensity, 0) || !Is(state.FogStart, 0) || !Is(state.FogEnd, 0))
        {
            output.Write("  Fog {\n");
            if (state.FogMode >= 0) output.Write($"   Mode {state.FogMode switch { 0 => "Off", 1 => "Linear", 2 => "Exp", 3 => "Exp2", _ => "Off" }}\n");
            if (fog != default) output.Write($"   Color ({Number(fog.X)},{Number(fog.Y)},{Number(fog.Z)},{Number(fog.W)})\n");
            if (!Is(state.FogDensity, 0)) output.Write($"   Density {Value(state.FogDensity)}\n");
            if (!Is(state.FogStart, 0) || !Is(state.FogEnd, 0)) output.Write($"   Range {Value(state.FogStart)}, {Value(state.FogEnd)}\n");
            output.Write("  }\n");
        }
        if (state.Lighting) output.Write("  Lighting On\n");
        output.Write($"  GpuProgramID {state.GpuProgramId.ToString(CultureInfo.InvariantCulture)}\n");
    }

    private static bool DefaultStencil(ShaderStencilState state)
        => Is(state.Pass, 0) && Is(state.Fail, 0) && Is(state.ZFail, 0) && Is(state.Compare, 8);

    private static void WriteStencil(TextWriter output, ShaderStencilState state, string suffix)
    {
        if (DefaultStencil(state)) return;
        output.Write($"   Comp{suffix} {Compare(state.Compare, "Disabled")}\n");
        output.Write($"   Pass{suffix} {StencilOperation(state.Pass)}\n");
        output.Write($"   Fail{suffix} {StencilOperation(state.Fail)}\n");
        output.Write($"   ZFail{suffix} {StencilOperation(state.ZFail)}\n");
    }

    private static string Compare(ShaderFloatValue value, string disabled) => EnumValue(value, value.Value switch
    {
        0 => disabled, 1 => "Never", 2 => "Less", 3 => "Equal", 4 => "LEqual",
        5 => "Greater", 6 => "NotEqual", 7 => "GEqual", _ => "Always",
    });

    private static string StencilOperation(ShaderFloatValue value) => EnumValue(value, value.Value switch
    {
        1 => "Zero", 2 => "Replace", 3 => "IncrSat", 4 => "DecrSat", 5 => "Invert",
        6 => "IncrWrap", 7 => "DecrWrap", _ => "Keep",
    });

    private static string BlendFactor(ShaderFloatValue value) => EnumValue(value, value.Value switch
    {
        0 => "Zero", 2 => "DstColor", 3 => "SrcColor", 4 => "OneMinusDstColor", 5 => "SrcAlpha",
        6 => "OneMinusSrcColor", 7 => "DstAlpha", 8 => "OneMinusDstAlpha", 9 => "SrcAlphaSaturate",
        10 => "OneMinusSrcAlpha", _ => "One",
    });

    private static string BlendOperation(ShaderFloatValue value) => EnumValue(value, value.Value switch
    {
        1 => "Sub", 2 => "RevSub", 3 => "Min", 4 => "Max", 5 => "LogicalClear", 6 => "LogicalSet",
        7 => "LogicalCopy", 8 => "LogicalCopyInverted", 9 => "LogicalNoop", 10 => "LogicalInvert",
        11 => "LogicalAnd", 12 => "LogicalNand", 13 => "LogicalOr", 14 => "LogicalNor", 15 => "LogicalXor",
        16 => "LogicalEquiv", 17 => "LogicalAndReverse", 18 => "LogicalAndInverted", 19 => "LogicalOrReverse",
        20 => "LogicalOrInverted", _ => "Add",
    });
}
