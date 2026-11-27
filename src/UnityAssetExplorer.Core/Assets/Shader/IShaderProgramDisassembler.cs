namespace UnityAssetExplorer.Core.Assets.Shader;

/// <summary>The Native boundary. Input is one validated bytecode range, never the Unity wrapper.</summary>
public interface IShaderProgramDisassembler
{
    ShaderDisassemblyResult Disassemble(ShaderGpuProgramType programType, ReadOnlySpan<byte> bytecode,
        CancellationToken cancellationToken = default);
}

public sealed record ShaderDisassemblyResult(string? Text, string? Error)
{
    public bool Success => Text is not null && Error is null;
}
