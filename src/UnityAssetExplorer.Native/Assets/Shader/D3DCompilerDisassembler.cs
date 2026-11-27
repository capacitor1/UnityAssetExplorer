using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Native.Assets.Shader;

public sealed record D3DCompilerOptions
{
    public string LibraryPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "native", "win-x64", "d3dcompiler_47.dll");

    /// <summary>
    /// Pinned SHA-256 of the audited Windows SDK redistributable (see native/README.md). It is
    /// verified before loading. Set to null/empty only when intentionally supplying a different
    /// but trusted d3dcompiler build through <see cref="LibraryPath"/>.
    /// </summary>
    public string? ExpectedSha256 { get; init; } =
        "A05F99734F7C4822FEFC12B367AF21FD0976ED6608752FB1E1E80B6ECE7ECBBB";
}

/// <summary>Microsoft D3DDisassemble. No device/context creation, and no game-provided DLLs.</summary>
public sealed unsafe class D3DCompilerDisassembler(D3DCompilerOptions? options = null) : IShaderProgramDisassembler, IDisposable
{
    private readonly D3DCompilerOptions _options = options ?? new();
    private readonly Lock _gate = new();
    private NativeModule? _library;
    private nint _function;
    private string? _loadError;
    private bool _attempted;
    private bool _disposed;

    public ShaderDisassemblyResult Disassemble(ShaderGpuProgramType programType, ReadOnlySpan<byte> bytecode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (programType is (< ShaderGpuProgramType.DX9VertexSM20 or > ShaderGpuProgramType.DX11DomainSM50) and not
            ShaderGpuProgramType.D3D11CombinedStage)
            return new(null, $"D3DCompiler does not support {programType}.");
        if (programType >= ShaderGpuProgramType.DX10Level9Vertex)
        {
            if (!DxbcContainer.TryGetLength(bytecode, out var size) || size != bytecode.Length)
                return new(null, "D3DCompiler requires an exact, validated DXBC container.");
        }
        else if (bytecode.Length < 8 || (bytecode.Length & 3) != 0 ||
                 BinaryPrimitives.ReadUInt32LittleEndian(bytecode[^4..]) != 0x0000FFFF)
            return new(null, "Invalid Direct3D 9 shader bytecode.");

        NativeModule library;
        var addedReference = false;
        nint function;
        lock (_gate)
        {
            if (_disposed) return new(null, "D3DCompiler provider is disposed.");
            if (!_attempted) Load();
            if (_library is null) return new(null, _loadError ?? "D3DCompiler is unavailable.");
            library = _library;
            function = _function;
            library.DangerousAddRef(ref addedReference);
        }

        nint blob = 0;
        try
        {
            var disassemble = (delegate* unmanaged[Stdcall]<void*, nuint, uint, byte*, nint*, int>)function;
            int result;
            fixed (byte* code = bytecode)
                result = disassemble(code, (nuint)bytecode.Length, 0, null, &blob);
            if (result < 0 || blob == 0) return new(null, $"D3DDisassemble failed (HRESULT 0x{result:X8}).");
            // ID3DBlob : IUnknown, followed by GetBufferPointer/GetBufferSize.
            var vtable = *(nint**)blob;
            var getPointer = (delegate* unmanaged[Stdcall]<nint, nint>)vtable[3];
            var getSize = (delegate* unmanaged[Stdcall]<nint, nuint>)vtable[4];
            var length = getSize(blob);
            var pointer = getPointer(blob);
            if (pointer == 0)
                return new(null, "D3DDisassemble returned an empty or invalid blob.");
            if (length > (nuint)Array.MaxLength)
                throw new SystemCapacityException(
                    $"D3DDisassemble output length {length} exceeds CLR Array.MaxLength ({Array.MaxLength}).");
            var bytes = new ReadOnlySpan<byte>((void*)pointer, checked((int)length));
            if (!bytes.IsEmpty && bytes[^1] == 0) bytes = bytes[..^1];
            var text = Encoding.UTF8.GetString(bytes);
            cancellationToken.ThrowIfCancellationRequested();
            return new(text, null);
        }
        finally
        {
            if (blob != 0)
            {
                var release = (delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)blob)[2];
                _ = release(blob);
            }
            if (addedReference) library.DangerousRelease();
        }
    }

    private void Load()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            _loadError = "bundled D3DCompiler requires Windows x64.";
            _attempted = true;
            return;
        }
        try
        {
            var path = Path.GetFullPath(_options.LibraryPath);
            // Keep a read lease (deny write/delete) across PE/version validation and the load so the
            // inspected file cannot be replaced before NativeLibrary.TryLoad maps it.
            using var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using (var pe = new PEReader(lease, PEStreamOptions.LeaveOpen))
            {
                if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64)
                {
                    _loadError = "D3DCompiler DLL architecture is not x64.";
                    _attempted = true;
                    return;
                }
            }
            var version = FileVersionInfo.GetVersionInfo(path);
            if (version.FileMajorPart < 6 || version.FileDescription is null)
            {
                _loadError = "D3DCompiler DLL has no supported version resource.";
                _attempted = true;
                return;
            }
            if (_options.ExpectedSha256 is { Length: > 0 } expected)
            {
                lease.Position = 0;
                var digest = Convert.ToHexString(SHA256.HashData(lease));
                if (!string.Equals(digest, expected, StringComparison.Ordinal))
                {
                    _loadError = "D3DCompiler SHA-256 does not match the audited binary.";
                    _attempted = true;
                    return;
                }
            }
            if (!NativeLibrary.TryLoad(path, out var handle))
            {
                _loadError = $"cannot load D3DCompiler from '{path}'.";
                _attempted = true;
                return;
            }
            _library = new NativeModule(handle);
            if (!NativeLibrary.TryGetExport(handle, "D3DDisassemble", out _function))
            {
                _loadError = "D3DDisassemble export is missing.";
                _library.Dispose();
                _library = null;
            }
            _attempted = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or
            ArgumentException or System.ComponentModel.Win32Exception or NotSupportedException or
            System.Security.SecurityException)
        {
            _loadError = $"D3DCompiler load failed: {ex.Message}";
            _attempted = true;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _library?.Dispose();
            _library = null;
        }
    }

    private sealed class NativeModule : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal NativeModule(nint handle) : base(true) => SetHandle(handle);
        protected override bool ReleaseHandle()
        {
            NativeLibrary.Free(handle);
            return true;
        }
    }
}
