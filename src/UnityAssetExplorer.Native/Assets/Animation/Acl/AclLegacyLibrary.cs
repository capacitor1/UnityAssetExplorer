using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>Only a disposable worker uses this legacy pointer-only ABI. It cannot reclaim the library's private context leaks.</summary>
internal sealed unsafe class AclLegacyLibrary : IDisposable
{
    public const string Sha256 = "72F3835A44590DE65E4D20DB1F80D1B66B6C849983FBCB4CC39B1598515A80EF";
    private readonly nint _module;
    private readonly delegate* unmanaged[Stdcall]<void*, void*, void*, Output*, void> _decode;
    private readonly delegate* unmanaged[Stdcall]<Output*, void> _release;
    private bool _disposed;

    public static void ValidateIdentity(string path)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("AnimeStudio.ACL.DB requires Windows x64.");
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("\\\\", StringComparison.Ordinal))
            throw new ArgumentException("ACL requires an explicit fully qualified local library path.", nameof(path));
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var pe = new PEReader(file, PEStreamOptions.LeaveOpen))
        {
            if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || pe.PEHeaders.PEHeader?.Magic != PEMagic.PE32Plus ||
                pe.PEHeaders.CorHeader is not null || (pe.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) == 0)
                throw new BadImageFormatException("ACL must be the audited unmanaged AMD64 PE32+ DLL.");
        }
        file.Position = 0;
        if (Convert.ToHexString(SHA256.HashData(file)) != Sha256)
            throw new BadImageFormatException("ACL DLL checksum does not match the audited AnimeStudio.ACL.DB binary.");
        var v = FileVersionInfo.GetVersionInfo(path);
        if (v.FileVersion != "1.0.0.1" || v.ProductVersion != "1.0.0.1" || v.FileDescription != "AnimeStudio.ACL.DB")
            throw new BadImageFormatException("ACL DLL version/identity is not AnimeStudio.ACL.DB 1.0.0.1.");
    }

    public AclLegacyLibrary(string path)
    {
        using var identityLease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ValidateIdentity(path);
        // No PATH lookup, game DLL search or download. The worker is the only native execution boundary.
        _module = NativeLibrary.Load(path);
        try
        {
            _decode = (delegate* unmanaged[Stdcall]<void*, void*, void*, Output*, void>)NativeLibrary.GetExport(_module, "DecompressTracks");
            _release = (delegate* unmanaged[Stdcall]<Output*, void>)NativeLibrary.GetExport(_module, "Dispose");
        }
        catch { NativeLibrary.Free(_module); throw; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Output
    {
        public nint Values; public int ValuesCount;
        public nint Times; public int TimesCount;
    }
    public void Decode(nint tracks, nint database, nint bulk, ref Output output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        fixed (Output* result = &output) _decode((void*)tracks, (void*)database, (void*)bulk, result);
    }
    public void Release(ref Output output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        fixed (Output* result = &output) _release(result);
        output = default;
    }
    public void Dispose() { if (_disposed) return; _disposed = true; NativeLibrary.Free(_module); }
}
