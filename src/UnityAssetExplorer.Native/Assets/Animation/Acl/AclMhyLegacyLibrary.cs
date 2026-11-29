using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>
/// Legacy uniformly-sampled ACL decoder (AnimeStudio.ACL.MHY, MIT). Only a disposable worker
/// invokes this pointer-only ABI; process exit reclaims its private contexts.
/// </summary>
internal sealed unsafe class AclMhyLegacyLibrary : IDisposable
{
    public const string Sha256 = "8CEAA1B21E9D0312AD029D60B77686F676830EC41B2A1ADF94BE48BC334476AF";
    private readonly nint _module;
    private readonly delegate* unmanaged[Cdecl]<void*, Output*, void> _decode;
    private readonly delegate* unmanaged[Cdecl]<Output*, void> _release;
    private bool _disposed;

    public static void ValidateIdentity(string path)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("AnimeStudio.ACL.MHY requires Windows x64.");
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("\\\\", StringComparison.Ordinal))
            throw new ArgumentException("ACL MHY requires an explicit fully qualified local library path.", nameof(path));
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var pe = new PEReader(file, PEStreamOptions.LeaveOpen))
        {
            if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.PEHeader?.Magic != PEMagic.PE32Plus ||
                pe.PEHeaders.CorHeader is not null || (pe.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) == 0)
                throw new BadImageFormatException("ACL MHY must be the audited unmanaged AMD64 PE32+ DLL.");
        }
        file.Position = 0;
        if (Convert.ToHexString(SHA256.HashData(file)) != Sha256)
            throw new BadImageFormatException("ACL MHY DLL checksum does not match the audited AnimeStudio.ACL.MHY binary.");
        var v = FileVersionInfo.GetVersionInfo(path);
        if (v.FileVersion != "1.0.0.1" || v.ProductVersion != "1.0.0.1" || v.FileDescription != "AnimeStudio.ACL.MHY")
            throw new BadImageFormatException("ACL MHY DLL version/identity is not AnimeStudio.ACL.MHY 1.0.0.1.");
    }

    public AclMhyLegacyLibrary(string path)
    {
        using var identityLease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ValidateIdentity(path);
        _module = NativeLibrary.Load(path);
        try
        {
            _decode = (delegate* unmanaged[Cdecl]<void*, Output*, void>)NativeLibrary.GetExport(_module, "DecompressClip");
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
        public nint Values;
        public int ValuesCount;
        public nint Times;
        public int TimesCount;
    }

    public void Decode(nint data, ref Output output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        fixed (Output* result = &output) _decode((void*)data, result);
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
