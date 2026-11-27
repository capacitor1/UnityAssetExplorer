// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 UnityAssetExplorer contributors

using System.Buffers;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.Container.Bundle;
using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Native.Formats.Oodle;

/// <summary>Lazy Windows x64 adapter for the public Ooz_Decompress export, not the proprietary Oodle DLL.</summary>
/// <remarks>
/// The host owns this provider; input and output are borrowed and are never disposed, flushed or repositioned.
/// Each call accepts one independent compressed block, not an entire bundle, and writes only its logical decoded
/// bytes. Calls use independent buffers and decoder state. Dispose prevents new native calls while SafeHandle
/// references let calls already admitted finish without unloading their code. Native decompression itself has
/// no cooperative cancellation or callbacks; cancellation is checked before/after it and in both I/O loops.
/// Ooz is not a fuzz-safe codec. Envelope checks cannot turn native memory faults into managed exceptions.
/// </remarks>
public sealed unsafe class OozBlockDecoder : IBundleBlockDecoder, IDisposable
{
    // This is the binary actually present in the approved AnimeStudio workspace, not its stale 1.0.0.1 .rc file.
    private const string LibrarySha256 = "C4BDB9DF0EF484E5E17EE1D32359769662055DA7460569CB10AA9F303D706D27";
    private const int CopyBufferSize = 64 * 1024;
    private const int SharedPoolBufferSize = 1024 * 1024;

    // kraken.cpp:4195-4196 explicitly permits writes past dst_size. These 64 bytes are an ABI requirement,
    // not a software quota, estimated headroom, or part of the data written to the caller's stream.
    private const int SafeSpace = 64;

    private readonly string _libraryPath;
    private readonly Lock _gate = new();
    private NativeModule? _library;
    private nint _function;
    private Exception? _loadFailure;
    private bool _attempted;
    private bool _disposed;

    /// <summary>Creates an unloaded provider. The default location is the host's native/win-x64 directory.</summary>
    public OozBlockDecoder(OozOptions? options = null)
    {
        var path = (options ?? new OozOptions()).LibraryPath;
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Ooz requires a fully qualified local DLL path.", nameof(options));

        _libraryPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(_libraryPath);
        // Keep extended drive paths usable without accepting UNC shares or Win32 device namespaces.
        if (root is not null && root.StartsWith(@"\\", StringComparison.Ordinal) &&
            !(root.Length == 7 && root.StartsWith(@"\\?\", StringComparison.Ordinal) && root[5] == ':'))
            throw new ArgumentException("Ooz requires a local drive path, not a network or device path.", nameof(options));
    }

    /// <summary>Stable, diagnostic identity of this explicitly registered backend.</summary>
    public string Name => "Ooz (AnimeStudio.Ooz)";

    /// <summary>The algorithm implemented here; numeric container flags are interpreted outside Native.</summary>
    public BundleCompression Compression => BundleCompression.Oodle;

    /// <summary>Decodes exactly one independent block into the borrowed destination at its current position.</summary>
    /// <exception cref="SystemCapacityException">
    /// The current block cannot be represented by the native signed-int input/offset/result or a CLR byte array,
    /// including the destination's mandatory 64-byte ABI tail. There is no application-defined block-size quota.
    /// </exception>
    /// <exception cref="NotSupportedException">The pinned local Windows x64 backend is unavailable .</exception>
    /// <exception cref="InvalidDataException">The block envelope is invalid or native returned a non-exact length.</exception>
    public void Decode(IRandomAccessSource input, Stream output, long decodedLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(decodedLength);
        cancellationToken.ThrowIfCancellationRequested();
        if (!output.CanWrite)
            throw new ArgumentException("Ooz requires a writable destination stream.", nameof(output));

        var inputLength = input.Length;
        if (inputLength < 0)
            throw new InvalidDataException($"negative Ooz source length for '{input.Name}'.");
        if (inputLength > int.MaxValue)
            throw new SystemCapacityException(
                $"Ooz block '{input.Name}' has {inputLength} compressed bytes; Ooz_Decompress src_len is a signed 32-bit int.");
        if (decodedLength > int.MaxValue)
            throw new SystemCapacityException(
                $"Ooz block '{input.Name}' requests {decodedLength} decoded bytes. Although dst_size is size_t, " +
                "Kraken_Decompress uses a signed 32-bit cumulative offset and return value.");
        if (inputLength > Array.MaxLength)
            throw new SystemCapacityException(
                $"Ooz block '{input.Name}' requires a {inputLength}-byte input array; CLR Array.MaxLength is {Array.MaxLength}.");

        var destinationCapacity = decodedLength + SafeSpace;
        if (destinationCapacity > Array.MaxLength)
            throw new SystemCapacityException(
                $"Ooz block '{input.Name}' requires {decodedLength} decoded bytes plus the native ABI's {SafeSpace}-byte " +
                $"SAFE_SPACE tail; the {destinationCapacity}-byte array exceeds CLR Array.MaxLength ({Array.MaxLength}).");

        if (decodedLength == 0)
        {
            lock (_gate) ObjectDisposedException.ThrowIf(_disposed, this);
            if (inputLength != 0)
                throw new InvalidDataException($"nonempty Ooz block '{input.Name}' declares zero decoded bytes.");
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }
        if (inputLength < 2)
            throw new InvalidDataException($"Ooz block '{input.Name}' is missing its two-byte stream header.");

        var addedReference = false;
        NativeModule library;
        nint function;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_attempted) Load(cancellationToken);
            if (_library is null)
                throw new NotSupportedException(
                    $"Ooz is unavailable at '{_libraryPath}': {_loadFailure?.Message}", _loadFailure);
            library = _library;
            function = _function;
            library.DangerousAddRef(ref addedReference);
        }

        byte[]? compressed = null;
        byte[]? decoded = null;
        var compressedPooled = false;
        var decodedPooled = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var compressedLength = (int)inputLength;
            var logicalLength = (int)decodedLength;
            compressed = AllocateBlockBuffer(compressedLength, out compressedPooled);
            ReadBlock(input, compressed.AsSpan(0, compressedLength), cancellationToken);
            OozFrameValidator.Validate(compressed.AsSpan(0, compressedLength), logicalLength, input.Name, cancellationToken);
            decoded = AllocateBlockBuffer((int)destinationCapacity, out decodedPooled);
            decoded.AsSpan(logicalLength, SafeSpace).Clear();

            // kraken.cpp:4188-4193: C linkage, 14 arguments, int return. No WINAPI/stdcall declaration;
            // Cdecl uses the unified Windows x64 ABI. Arguments 4, 9 and 13 really are size_t (nuint).
            // The ten trailing compatibility arguments are ignored by this audited implementation.
            var decompress = (delegate* unmanaged[Cdecl]<byte*, int, byte*, nuint, int, int, int,
                byte*, nuint, void*, void*, void*, nuint, int, int>)function;
            cancellationToken.ThrowIfCancellationRequested();
            int written;
            fixed (byte* source = compressed)
            fixed (byte* destination = decoded)
                written = decompress(source, compressedLength, destination, (nuint)logicalLength,
                    1, 0, 0, null, 0, null, null, null, 0, 3);
            cancellationToken.ThrowIfCancellationRequested();
            if (written != logicalLength)
                throw new InvalidDataException(
                    $"Ooz_Decompress returned {written} bytes for '{input.Name}'; expected exactly {logicalLength}.");

            for (var offset = 0; offset < logicalLength;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(CopyBufferSize, logicalLength - offset);
                output.Write(decoded.AsSpan(offset, count));
                cancellationToken.ThrowIfCancellationRequested();
                offset += count;
            }
        }
        finally
        {
            if (compressedPooled && compressed is { Length: <= SharedPoolBufferSize }) ArrayPool<byte>.Shared.Return(compressed);
            if (decodedPooled && decoded is { Length: <= SharedPoolBufferSize }) ArrayPool<byte>.Shared.Return(decoded);
            if (addedReference) library.DangerousRelease();
        }
    }

    private static byte[] AllocateBlockBuffer(int length, out bool pooled)
    {
        // Pooling is only an execution strategy; larger valid blocks get their own temporary arrays.
        pooled = length <= SharedPoolBufferSize;
        return pooled ? ArrayPool<byte>.Shared.Rent(length) : GC.AllocateUninitializedArray<byte>(length);
    }

    private static void ReadBlock(IRandomAccessSource input, Span<byte> destination, CancellationToken cancellationToken)
    {
        for (var offset = 0; offset < destination.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(CopyBufferSize, destination.Length - offset);
            var read = input.Read(offset, destination.Slice(offset, count));
            cancellationToken.ThrowIfCancellationRequested();
            if (read <= 0)
                throw new EndOfStreamException($"Ooz block '{input.Name}' ended at compressed offset {offset}.");
            if (read > count)
                throw new InvalidDataException($"source '{input.Name}' returned an invalid read count at {offset}.");
            offset += read;
        }
    }

    // Called only under _gate. The file remains open without write/delete sharing through validation and load,
    // so the path cannot normally be replaced between hash validation and loading on Windows.
    private void Load(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            _loadFailure = new PlatformNotSupportedException("The bundled Ooz backend requires a Windows x64 process.");
            _attempted = true;
            return;
        }

        try
        {
            using var stream = new FileStream(_libraryPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using (var pe = new PEReader(stream, PEStreamOptions.LeaveOpen))
            {
                var headers = pe.PEHeaders;
                if (headers.CoffHeader.Machine != Machine.Amd64 ||
                    headers.PEHeader is not { Magic: PEMagic.PE32Plus } || headers.CorHeader is not null ||
                    (headers.CoffHeader.Characteristics & Characteristics.Dll) == 0)
                    throw new BadImageFormatException("Ooz must be an unmanaged AMD64 PE32+ DLL.");
            }

            var version = FileVersionInfo.GetVersionInfo(_libraryPath);
            if (version.FileMajorPart != 1 || version.FileMinorPart != 0 || version.FileBuildPart != 0 ||
                version.FilePrivatePart != 0 || version.ProductMajorPart != 1 || version.ProductMinorPart != 0 ||
                version.ProductBuildPart != 0 || version.ProductPrivatePart != 0 ||
                !string.Equals(version.FileDescription, "AnimeStudio.Ooz", StringComparison.Ordinal) ||
                !string.Equals(version.OriginalFilename, "AnimeStudio.Ooz.dll", StringComparison.OrdinalIgnoreCase))
                throw new BadImageFormatException("Ooz does not have the audited AnimeStudio.Ooz 1.0.0.0 version resource.");

            stream.Position = 0;
            var digest = SHA256.HashData(stream);
            if (!Convert.ToHexString(digest).Equals(LibrarySha256, StringComparison.Ordinal))
                throw new BadImageFormatException("Ooz SHA-256 does not match the audited binary; its ABI must be reviewed before use.");
            cancellationToken.ThrowIfCancellationRequested();

            // Allocate the SafeHandle before obtaining an OS handle, so even allocation failure cannot leak a module.
            var module = new NativeModule();
            try
            {
                // Only this absolute local file and its directory/System32 dependencies may be considered.
                if (!NativeLibrary.TryLoad(_libraryPath, typeof(OozBlockDecoder).Assembly,
                    DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32, out var handle))
                    throw new DllNotFoundException("Windows could not load the bundled Ooz DLL.");
                module.Initialize(handle);
                if (!NativeLibrary.TryGetExport(handle, "Ooz_Decompress", out var function))
                    throw new EntryPointNotFoundException("The Ooz_Decompress export is missing.");
                _library = module;
                _function = function;
            }
            catch
            {
                module.Dispose();
                throw;
            }
            _attempted = true;
        }
        catch (Exception ex) when (ex is BadImageFormatException or EntryPointNotFoundException or
            ArgumentException or NotSupportedException)
        {
            // Definitive identity/ABI mismatch: do not retry this binary for the process lifetime.
            _loadFailure = ex;
            _attempted = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or DllNotFoundException)
        {
            // Transient availability failures (deployment, AV lock, sharing) may recover.
            _loadFailure = ex;
        }
    }

    /// <summary>Prevents new native calls and releases the module after all admitted calls release their references.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _library?.Dispose();
            _library = null;
            _function = 0;
        }
    }

    private sealed class NativeModule : SafeHandleZeroOrMinusOneIsInvalid
    {
        internal NativeModule() : base(true) { }

        internal void Initialize(nint handle) => SetHandle(handle);

        protected override bool ReleaseHandle()
        {
            NativeLibrary.Free(handle);
            return true;
        }
    }
}
