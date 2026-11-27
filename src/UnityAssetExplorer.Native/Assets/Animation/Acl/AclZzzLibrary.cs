using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>
/// Split transform/scalar ACL decoder (AnimeStudio.ACL.ZZZV2, MIT plus the vendored ACL
/// and Realtime Math trees). Only a disposable worker invokes this pointer-only ABI.
/// </summary>
internal sealed unsafe class AclZzzLibrary : IDisposable
{
    // Build artifact created from the audited AnimeStudio.ACL.ZZZV2 source in licenses/acl.
    public const string Sha256 = "6D6EDD8CBC9BFBD34357554AAA909BE298E8946E9ED2875983DC9969B5EB4523";
    private readonly nint _module;
    private readonly delegate* unmanaged[Cdecl]<void*, int, void*, int, void*, int, void*, int, Output*, void> _decode;
    private readonly delegate* unmanaged[Cdecl]<nint> _lastError;
    private readonly delegate* unmanaged[Cdecl]<Output*, void> _release;
    private bool _disposed;

    public static void ValidateIdentity(string path)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("AnimeStudio.ACL.ZZZV2 requires Windows x64.");
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("\\\\", StringComparison.Ordinal))
            throw new ArgumentException("ACL ZZZV2 requires an explicit fully qualified local library path.", nameof(path));
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var pe = new PEReader(file, PEStreamOptions.LeaveOpen))
        {
            if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.PEHeader?.Magic != PEMagic.PE32Plus ||
                pe.PEHeaders.CorHeader is not null || (pe.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) == 0)
                throw new BadImageFormatException("ACL ZZZV2 must be the audited unmanaged AMD64 PE32+ DLL.");
        }

        file.Position = 0;
        if (Convert.ToHexString(SHA256.HashData(file)) != Sha256)
            throw new BadImageFormatException("ACL ZZZV2 DLL checksum does not match the audited AnimeStudio.ACL.ZZZV2 build.");
    }

    public AclZzzLibrary(string path)
    {
        using var identityLease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ValidateIdentity(path);
        _module = NativeLibrary.Load(path);
        try
        {
            _decode = (delegate* unmanaged[Cdecl]<void*, int, void*, int, void*, int, void*, int, Output*, void>)
                NativeLibrary.GetExport(_module, "DecompressTracksZZZ");
            _lastError = (delegate* unmanaged[Cdecl]<nint>)NativeLibrary.GetExport(_module, "GetLastDecompressError");
            _release = (delegate* unmanaged[Cdecl]<Output*, void>)NativeLibrary.GetExport(_module, "Dispose");
        }
        catch
        {
            NativeLibrary.Free(_module);
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Output
    {
        public nint Values; public int ValuesCount;
        public nint Times; public int TimesCount;
    }

    public void Decode(nint transform, int transformSize, nint scalar, int scalarSize,
        nint database, int databaseSize, nint bulk, int bulkSize, ref Output output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        fixed (Output* result = &output)
            _decode((void*)transform, transformSize, (void*)scalar, scalarSize,
                (void*)database, databaseSize, (void*)bulk, bulkSize, result);
    }

    public string GetLastError()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var pointer = _lastError();
        return pointer == 0 ? string.Empty : Marshal.PtrToStringUTF8(pointer) ?? string.Empty;
    }

    public void Release(ref Output output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        fixed (Output* result = &output) _release(result);
        output = default;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NativeLibrary.Free(_module);
    }
}
