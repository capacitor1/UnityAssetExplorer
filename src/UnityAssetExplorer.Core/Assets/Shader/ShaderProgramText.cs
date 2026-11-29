using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Shader;

internal static class ShaderProgramText
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static bool IsConsole(ShaderGpuProgramType type)
        => type is >= ShaderGpuProgramType.ConsoleVS and <= ShaderGpuProgramType.ConsoleGS or ShaderGpuProgramType.PS5NGGC;

    internal static string Convert(ShaderGpuProgram program, IShaderProgramDisassembler? disassembler,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var length = checked((int)program.Code.Length);
        var pooled = length <= 1 << 20;
        var buffer = pooled ? ArrayPool<byte>.Shared.Rent(length) : GC.AllocateUninitializedArray<byte>(length);
        try
        {
            var code = buffer.AsSpan(0, length);
            program.Code.ReadExactly(0, code);
            var output = new StringBuilder();
            Keywords(output, "Keywords", program.Keywords);
            Keywords(output, "Local Keywords", program.LocalKeywords);
            output.Append('"');
            if (length != 0)
            {
                string text;
                ReadOnlySpan<byte> hashBytes = code;
                if (program.Type is >= ShaderGpuProgramType.GLLegacy and <= ShaderGpuProgramType.GLCore43)
                {
                    text = DecodeText(code, "GL");
                }
                else if (program.Type is >= ShaderGpuProgramType.DX9VertexSM20 and <= ShaderGpuProgramType.DX11DomainSM50 or
                    ShaderGpuProgramType.D3D11CombinedStage)
                {
                    if (program.Type >= ShaderGpuProgramType.DX10Level9Vertex)
                    {
                        var range = DxbcContainer.Locate(code);
                        hashBytes = code.Slice(range.Offset, range.Length);
                    }
                    if (disassembler is null) throw new NotSupportedException("Direct3D shader export requires a registered disassembler.");
                    var result = disassembler.Disassemble(program.Type, hashBytes, cancellationToken);
                    if (!result.Success) throw new InvalidDataException(result.Error ?? "Direct3D disassembly failed.");
                    text = result.Text!;
                }
                else if (program.Type is ShaderGpuProgramType.MetalVS or ShaderGpuProgramType.MetalFS)
                {
                    if (length < 4) throw new InvalidDataException("Truncated Metal shader header.");
                    var offset = 4;
                    if (BinaryPrimitives.ReadUInt32LittleEndian(code) == 0xF00DCAFE)
                    {
                        if (length < 8) throw new InvalidDataException("Truncated Metal offset.");
                        offset = BinaryPrimitives.ReadInt32LittleEndian(code[4..]);
                    }
                    if (offset < 0 || offset >= length) throw new InvalidDataException("Metal shader offset is outside the program.");
                    var end = code[offset..].IndexOf((byte)0);
                    if (end < 0) throw new InvalidDataException("Unterminated Metal entry point.");
                    text = DecodeText(code[(offset + end + 1)..], "Metal");
                }
                else if (program.Type == ShaderGpuProgramType.SPIRV)
                {
                    try
                    {
                        text = SpirVProgramText.Convert(buffer.AsMemory(0, length), cancellationToken);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
                    {
                        text = OpaqueText(code, program.Type, ex.Message, cancellationToken);
                    }
                }
                else if (IsConsole(program.Type))
                {
                    text = OpaqueText(code, program.Type, "platform console bytecode has no public disassembler", cancellationToken);
                }
                else throw new NotSupportedException($"Shader disassembly is unsupported for {program.Type}.");

                output.Append("// hash: ").Append(Hash(hashBytes).ToString("x8", CultureInfo.InvariantCulture)).Append('\n');
                output.Append(text.Replace("\r\n", "\n", StringComparison.Ordinal));
            }
            output.Append('"');
            cancellationToken.ThrowIfCancellationRequested();
            return output.ToString();
        }
        finally { if (pooled) ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>
    /// Comment-only opaque dump for a program type that has no serialized platform mapping.
    /// It intentionally does not fabricate a <c>SubProgram</c> platform name.
    /// </summary>
    internal static string OpaqueComment(ShaderGpuProgram program, string reason,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var length = checked((int)program.Code.Length);
        var pooled = length <= 1 << 20;
        var buffer = pooled ? ArrayPool<byte>.Shared.Rent(length) : GC.AllocateUninitializedArray<byte>(length);
        try
        {
            var code = buffer.AsSpan(0, length);
            program.Code.ReadExactly(0, code);
            var output = new StringBuilder();
            if (program.Keywords.Length != 0)
            {
                output.Append("// keywords:");
                foreach (var keyword in program.Keywords) output.Append(' ').Append(keyword);
                output.Append('\n');
            }

            if (program.LocalKeywords.Length != 0)
            {
                output.Append("// local keywords:");
                foreach (var keyword in program.LocalKeywords) output.Append(' ').Append(keyword);
                output.Append('\n');
            }

            return output.Append(OpaqueText(code, program.Type, reason, cancellationToken)).ToString();
        }
        finally
        {
            if (pooled) ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string DecodeText(ReadOnlySpan<byte> bytes, string format)
    {
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException ex)
        { throw new InvalidDataException($"{format} shader contains invalid UTF-8; refusing replacement characters.", ex); }
    }

    private static string OpaqueText(ReadOnlySpan<byte> bytes, ShaderGpuProgramType type, string reason,
        CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        text.Append("// OPAQUE BYTECODE: ").Append(type).Append(" (not disassembled)\n")
            .Append("// reason: ").Append(reason.Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal)).Append('\n')
            .Append("// encoding: base64; decoded-length: ").Append(bytes.Length.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append("// base64-begin\n");
        // A multiple of three makes independent lines concatenate to the canonical Base64 encoding.
        // Line size is an output buffering policy, not a limit on any program or its preserved data.
        const int lineBytes = 96;
        for (var offset = 0; offset < bytes.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(lineBytes, bytes.Length - offset);
            text.Append("// ").Append(System.Convert.ToBase64String(bytes.Slice(offset, count))).Append('\n');
            offset += count;
        }
        return text.Append("// base64-end\n").ToString();
    }

    private static void Keywords(StringBuilder output, string label, string[] keywords)
    {
        if (keywords.Length == 0) return;
        output.Append(label).Append(" { ");
        foreach (var keyword in keywords) output.Append(ShaderTextWriter.Quote(keyword)).Append(' ');
        output.Append("}\n");
    }

    // AnimeStudio's FNV-1 variant starts from zero, rather than the standard offset basis.
    private static ulong Hash(ReadOnlySpan<byte> bytes)
    {
        ulong hash = 0;
        foreach (var value in bytes) hash = unchecked(hash * 0x100000001B3) ^ value;
        return hash;
    }
}
