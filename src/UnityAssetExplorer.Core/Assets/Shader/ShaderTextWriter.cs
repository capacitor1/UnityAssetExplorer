// ShaderLab text semantics adapted from AnimeStudio.Utility/ShaderConverter.cs (MIT).
// Text is streamed; only one GPU program's disassembly is retained at a time.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Core.Assets.Shader;

internal sealed partial class ShaderTextWriter(
    ShaderView shader, IShaderProgramDisassembler? disassembler, TempCache cache,
    DiagnosticBag? diagnostics, long? objectPathId, CancellationToken cancellationToken)
{
    private long _opaquePrograms;
    private long _opaqueBytes;
    private static readonly string[] Stages = ["vp", "fp", "gp", "hp", "dp", "rtp"];
    internal const string Header = "//////////////////////////////////////////\n//\n// NOTE: This is *not* a valid shader file\n//\n///////////////////////////////////////////\n";

    internal void Write(TextWriter output)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var blobs = new ShaderBlobStore(shader, cache, cancellationToken);
        output.Write(Header);
        if (shader.HasScript)
        {
            using var stream = new SourceReadStream(shader.ScriptSource!, cancellationToken);
            using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096);
            if (shader.Platforms.Count == 0)
            {
                var chars = new char[4096];
                int read;
                while ((read = reader.Read(chars)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(chars.AsSpan(0, read));
                }
            }
            else
            {
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var match = ProgramIndex().Match(line);
                    if (match.Success)
                    {
                        output.Write(line.AsSpan(0, match.Index));
                        var index = uint.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
                        output.Write(ProgramText(blobs.ReadProgram(0, index)));
                        output.Write(line.AsSpan(match.Index + match.Length));
                    }
                    else output.Write(line);
                    output.Write('\n');
                }
            }
            return;
        }

        var parsed = shader.ParsedForm!;
        output.Write($"Shader {Quote(shader.Name)} {{\nProperties {{\n");
        foreach (var property in parsed.Properties) WriteProperty(output, property);
        output.Write("}\n");
        foreach (var subShader in parsed.SubShaders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Write("SubShader {\n");
            if (subShader.Lod != 0) output.Write($" LOD {subShader.Lod.ToString(CultureInfo.InvariantCulture)}\n");
            WriteTags(output, subShader.Tags, " ");
            foreach (var pass in subShader.Passes)
            {
                if (pass.Type == ShaderPassType.Use)
                {
                    output.Write($" UsePass {Quote(pass.UseName)}\n");
                    continue;
                }
                if (pass.Type == ShaderPassType.Grab)
                {
                    output.Write(" GrabPass {\n");
                    if (pass.TextureName.Length != 0) output.Write($"  {Quote(pass.TextureName)}\n");
                }
                else
                {
                    output.Write(" Pass {\n");
                    WriteState(output, pass.State);
                    // Flatten player subprograms once per pass; the loop below revisits stage 0 and 1.
                    var flattened = new ShaderSubProgramReference[]?[pass.Programs.Length];
                    for (var stage = 0; stage < pass.Programs.Length; stage++)
                    {
                        var info = pass.Programs[stage];
                        // Player builds can omit the editor subprograms entirely.
                        var references = info.SubPrograms.Length != 0
                            ? info.SubPrograms
                            : flattened[stage] ??= Flatten(info);
                        if (references.Length == 0 && shader.ReadOptions.HasCombinedStageProgram && stage == 1)
                        {
                            // A combined player record carries the fragment and vertex blobs under
                            // the first program slot; expose the fragment stage from the same record.
                            var first = pass.Programs[0];
                            references = first.SubPrograms.Length != 0 ? first.SubPrograms : flattened[0] ??= Flatten(first);
                        }
                        if (references.Length == 0) continue;
                        output.Write($"Program \"{Stages[stage]}\" {{\n");
                        WritePrograms(output, blobs, references, stage);
                        output.Write("}\n");
                    }
                }
                output.Write("}\n");
            }
            output.Write("}\n");
        }
        if (parsed.FallbackName.Length != 0) output.Write($"Fallback {Quote(parsed.FallbackName)}\n");
        if (parsed.CustomEditorName.Length != 0) output.Write($"CustomEditor {Quote(parsed.CustomEditorName)}\n");
        output.Write('}');
        if (_opaquePrograms != 0)
            diagnostics?.Add(new(DiagnosticSeverity.Warning, $"Shader '{shader.Name}' preserves {_opaquePrograms} console programs ({_opaqueBytes} bytes) as labeled Base64; these programs are not disassembled.",
                shader.DiagnosticFile, shader.DiagnosticOffset, objectPathId));
    }

    private static ShaderSubProgramReference[] Flatten(ShaderProgramInfo info)
        => info.PlayerSubPrograms.SelectMany(static value => value).ToArray();

    private void WritePrograms(TextWriter output, ShaderBlobStore blobs, ShaderSubProgramReference[] references, int stage)
    {
        foreach (var group in references.GroupBy(static item => (item.BlobIndex, item.ProgramType)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var platform = -1;
            for (var i = 0; i < shader.Platforms.Count; i++)
            {
                if (!IsUsable(shader.Platforms[i].Platform, group.Key.ProgramType)) continue;
                platform = i;
                break;
            }
            if (platform < 0)
            {
                if (group.Key.ProgramType == ShaderGpuProgramType.RayTracing &&
                    blobs.TryReadUnmappedRayTracing(group.Key.BlobIndex, group.First(), out var rayTracing))
                {
                    diagnostics?.Add(new(DiagnosticSeverity.Warning,
                        $"Shader '{shader.Name}' RayTracing: no serialized platform mapping; " +
                        "the program is preserved as opaque Base64 without a fabricated platform name.",
                        shader.DiagnosticFile, shader.DiagnosticOffset, objectPathId));
                    output.Write("// UAE: RayTracing program preserved without a serialized platform mapping.\n");
                    output.Write(ShaderProgramText.OpaqueComment(rayTracing!,
                        "RayTracing program has no serialized platform mapping", cancellationToken));
                    continue;
                }

                diagnostics?.Add(new(DiagnosticSeverity.Warning,
                    $"Shader '{shader.Name}' {group.Key.ProgramType}: no serialized platform carries this program; ShaderLab metadata is exported without it.",
                    shader.DiagnosticFile, shader.DiagnosticOffset, objectPathId));
                output.Write($"// UAE: no serialized platform for program type {group.Key.ProgramType}\n");
                continue;
            }
            if (shader.Platforms[platform].Segments.Length == 0)
            {
                diagnostics?.Add(new(DiagnosticSeverity.Warning,
                    $"Shader '{shader.Name}' {group.Key.ProgramType}: program code is stored in external subshader blobs and is not decoded; ShaderLab metadata is still exported.",
                    shader.DiagnosticFile, shader.DiagnosticOffset, objectPathId));
                continue;
            }
            ShaderGpuProgram program;
            try
            {
                program = blobs.ReadProgram(platform, group.Key.BlobIndex, stage, group.First());
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
                diagnostics?.Add(new(DiagnosticSeverity.Error,
                    $"Shader '{shader.Name}' {group.Key.ProgramType}: {ex.Message}",
                    shader.DiagnosticFile, shader.DiagnosticOffset, objectPathId, ex));
                continue;
            }
            if (program.Type != group.Key.ProgramType &&
                !(group.Key.ProgramType == ShaderGpuProgramType.D3D11CombinedStage &&
                  program.Type is >= ShaderGpuProgramType.DX11VertexSM40 and <= ShaderGpuProgramType.DX11DomainSM50))
                throw new InvalidDataException($"Shader '{shader.Name}' program type {program.Type} differs from metadata {group.Key.ProgramType}.");
            var text = ProgramText(program);
            var tiered = group.Select(static item => item.HardwareTier).Distinct().Skip(1).Any();
            foreach (var reference in group)
            {
                output.Write($"SubProgram \"{PlatformName(shader.Platforms[platform].Platform)} ");
                if (tiered) output.Write($"hw_tier{reference.HardwareTier.ToString("00", CultureInfo.InvariantCulture)} ");
                output.Write("\" {\n");
                // Recent player blobs may not retain keyword strings; their indices name them.
                if (program.Keywords.Length == 0 && program.LocalKeywords.Length == 0 &&
                    reference.KeywordIndices.Length > 0 && shader.ParsedForm!.KeywordNames.Length > 0)
                {
                    var names = shader.ParsedForm!.KeywordNames;
                    output.Write("Keywords { ");
                    foreach (var index in reference.KeywordIndices)
                    {
                        if (index >= names.Length)
                            throw new InvalidDataException($"Shader keyword index {index} exceeds {names.Length}.");
                        output.Write(Quote(names[index]));
                        output.Write(' ');
                    }
                    output.Write("}\n");
                }
                output.Write(text);
                output.Write("\n}\n");
            }
        }
    }

    private string ProgramText(ShaderGpuProgram program)
    {
        try
        {
            var text = ShaderProgramText.Convert(program, disassembler, cancellationToken);
            if (ShaderProgramText.IsConsole(program.Type) && program.Code.Length != 0)
            {
                _opaquePrograms++;
                _opaqueBytes = checked(_opaqueBytes + program.Code.Length);
            }
            return text;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            diagnostics?.Add(new Diagnostic(DiagnosticSeverity.Error,
                $"Shader '{shader.Name}' {program.Type}: {ex.Message}", program.Code.Name,
                ObjectPathId: objectPathId, Exception: ex));
            throw;
        }
    }

    private static void WriteProperty(TextWriter output, ShaderProperty property)
    {
        foreach (var attribute in property.Attributes) output.Write($"[{attribute}] ");
        foreach (var flag in Enum.GetValues<ShaderPropertyFlags>())
            if (flag != ShaderPropertyFlags.None && (property.Flags & flag) != 0) output.Write($"[{flag}] ");
        output.Write($"{property.Name} ({Quote(property.Description)}, ");
        var value = property.DefaultValue;
        output.Write(property.Type switch
        {
            ShaderPropertyType.Color => "Color", ShaderPropertyType.Vector => "Vector",
            ShaderPropertyType.Float => "Float", ShaderPropertyType.Int => "Int",
            ShaderPropertyType.Range => $"Range({Number(value.Y)}, {Number(value.Z)})",
            ShaderPropertyType.Texture => property.TextureDimension switch
            {
                1 => "any", 2 => "2D", 3 => "3D", 4 => "Cube", 5 => "2DArray", 6 => "CubeArray",
                _ => throw new NotSupportedException($"Shader texture dimension {property.TextureDimension} is unsupported."),
            },
            _ => throw new NotSupportedException($"Shader property type {property.Type} is unsupported."),
        });
        output.Write(") = ");
        output.Write(property.Type switch
        {
            ShaderPropertyType.Color or ShaderPropertyType.Vector =>
                $"({Number(value.X)},{Number(value.Y)},{Number(value.Z)},{Number(value.W)})",
            ShaderPropertyType.Texture => $"{Quote(property.DefaultTexture)} {{ }}",
            _ => Number(value.X),
        });
        output.Write('\n');
    }

    private static void WriteTags(TextWriter output, KeyValuePair<string, string>[] tags, string indent)
    {
        if (tags.Length == 0) return;
        output.Write($"{indent}Tags {{ ");
        foreach (var pair in tags) output.Write($"{Quote(pair.Key)} = {Quote(pair.Value)} ");
        output.Write("}\n");
    }

    private static string Number(float value) => float.IsFinite(value) ? value.ToString("R", CultureInfo.InvariantCulture) : "0";
    internal static string Quote(string value) => '"' + value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal) + '"';

    private static bool IsUsable(ShaderCompilerPlatform platform, ShaderGpuProgramType type) => platform switch
    {
        ShaderCompilerPlatform.GL => type == ShaderGpuProgramType.GLLegacy,
        ShaderCompilerPlatform.D3D9 => type is >= ShaderGpuProgramType.DX9VertexSM20 and <= ShaderGpuProgramType.DX9PixelSM30,
        ShaderCompilerPlatform.D3D11_9x => type is ShaderGpuProgramType.DX10Level9Vertex or ShaderGpuProgramType.DX10Level9Pixel,
        ShaderCompilerPlatform.D3D11 => type is >= ShaderGpuProgramType.DX11VertexSM40 and <= ShaderGpuProgramType.DX11DomainSM50
            or ShaderGpuProgramType.D3D11CombinedStage,
        ShaderCompilerPlatform.GLES20 => type == ShaderGpuProgramType.GLES,
        ShaderCompilerPlatform.GLES3Plus => type is >= ShaderGpuProgramType.GLES31AEP and <= ShaderGpuProgramType.GLES3,
        ShaderCompilerPlatform.OpenGLCore => type is >= ShaderGpuProgramType.GLCore32 and <= ShaderGpuProgramType.GLCore43,
        ShaderCompilerPlatform.Metal => type is ShaderGpuProgramType.MetalVS or ShaderGpuProgramType.MetalFS,
        ShaderCompilerPlatform.Vulkan => type == ShaderGpuProgramType.SPIRV,
        ShaderCompilerPlatform.PS5NGGC => type == ShaderGpuProgramType.PS5NGGC,
        ShaderCompilerPlatform.Xbox360 or ShaderCompilerPlatform.PS3 or ShaderCompilerPlatform.PSP2 or
        ShaderCompilerPlatform.PS4 or ShaderCompilerPlatform.XboxOne or ShaderCompilerPlatform.N3DS or
        ShaderCompilerPlatform.WiiU or ShaderCompilerPlatform.Switch or ShaderCompilerPlatform.XboxOneD3D12 or
        ShaderCompilerPlatform.GameCoreXboxOne or ShaderCompilerPlatform.GameCoreScarlett or ShaderCompilerPlatform.PS5
            => type is >= ShaderGpuProgramType.ConsoleVS and <= ShaderGpuProgramType.ConsoleGS,
        // A local 2019.4 player sample uses platform id 25 for a console (PS5NGGC)
        // program container; the enum value is not present in the 2019.4
        // ShaderCompilerPlatform list used by the reference reader.
        (ShaderCompilerPlatform)25 => type is >= ShaderGpuProgramType.ConsoleVS and <= ShaderGpuProgramType.ConsoleGS
            or ShaderGpuProgramType.PS5NGGC,
        _ => false,
    };

    private static string PlatformName(ShaderCompilerPlatform platform) => platform switch
    {
        ShaderCompilerPlatform.GL => "openGL", ShaderCompilerPlatform.D3D9 => "d3d9",
        ShaderCompilerPlatform.Xbox360 => "xbox360", ShaderCompilerPlatform.PS3 => "ps3",
        ShaderCompilerPlatform.D3D11 => "d3d11", ShaderCompilerPlatform.GLES20 => "gles",
        ShaderCompilerPlatform.D3D11_9x => "d3d11_9x", ShaderCompilerPlatform.GLES3Plus => "gles3",
        ShaderCompilerPlatform.PSP2 => "psp2", ShaderCompilerPlatform.PS4 => "ps4",
        ShaderCompilerPlatform.XboxOne or ShaderCompilerPlatform.GameCoreXboxOne => "xboxone",
        ShaderCompilerPlatform.Metal => "metal", ShaderCompilerPlatform.OpenGLCore => "glcore",
        ShaderCompilerPlatform.N3DS => "n3ds", ShaderCompilerPlatform.WiiU => "wiiu",
        ShaderCompilerPlatform.Vulkan => "vulkan", ShaderCompilerPlatform.Switch => "switch",
        ShaderCompilerPlatform.XboxOneD3D12 => "xboxone_d3d12", ShaderCompilerPlatform.GameCoreScarlett => "xbox_scarlett",
        ShaderCompilerPlatform.PS5 => "ps5", ShaderCompilerPlatform.PS5NGGC => "ps5_nggc",
        _ => platform.ToString(),
    };

    [GeneratedRegex(@"GpuProgramIndex\s+(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex ProgramIndex();
}
