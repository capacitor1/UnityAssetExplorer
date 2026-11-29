using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Native.Assets.Animation.Acl;
using UnityAssetExplorer.Native.Assets.Animation.Fbx;
using UnityAssetExplorer.Native.Assets.Shader;
using UnityAssetExplorer.Native.Formats.Oodle;

namespace UnityAssetExplorer.Map;

internal static class NativeSupport
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string AppBuildRoot = FindAppBuildRoot();

    public static string OozPath => Resolve("native", "win-x64", "AnimeStudio.Ooz.dll");
    public static string D3DPath => Resolve("native", "win-x64", "d3dcompiler_47.dll");
    public static string AclDbPath => Resolve("native", "win-x64", "AnimeStudio.ACL.DB.dll");
    public static string AclSrPath => Resolve("native", "win-x64", "AnimeStudio.ACL.SR.dll");
    public static string AclZzzPath => Resolve("native", "win-x64", "AnimeStudio.ACL.ZZZV2.dll");
    public static string AclWorkerPath => Resolve("UnityAssetExplorer.AclWorker.exe");
    public static string FbxPath => Resolve("native", "win-x64", "AnimeStudio.FBXNative.dll");

    public static OozBlockDecoder CreateOoz()
        => new(new OozOptions { LibraryPath = OozPath });

    public static D3DCompilerDisassembler CreateDisassembler()
        => new(new D3DCompilerOptions { LibraryPath = D3DPath });

    public static FbxNativeExporter CreateFbx() => new(FbxPath);

    public static AnimeStudioAclDecoder CreateAcl(CacheOptions cache)
        => new(new AclDecoderOptions
        {
            LibraryPath = AclDbPath,
            SrLibraryPath = AclSrPath,
            ZzzLibraryPath = AclZzzPath,
            WorkerExecutablePath = AclWorkerPath,
            Cache = cache,
        });

    private static string Resolve(params string[] relativeParts)
    {
        var relative = Path.Combine(relativeParts);
        var direct = Path.Combine(AppContext.BaseDirectory, relative);
        if (File.Exists(direct)) return direct;
        if (RepositoryRoot.Length != 0)
        {
            var repo = Path.Combine(RepositoryRoot, relative);
            if (File.Exists(repo)) return repo;
        }
        if (AppBuildRoot.Length != 0)
        {
            var app = Path.Combine(AppBuildRoot, relative);
            if (File.Exists(app)) return app;
        }
        return direct;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "UnityAssetExplorer.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }
        return string.Empty;
    }

    private static string FindAppBuildRoot()
    {
        if (RepositoryRoot.Length == 0) return string.Empty;
#if DEBUG
        var configuration = "Debug";
#else
        var configuration = "Release";
#endif
        var candidate = Path.Combine(RepositoryRoot, "src", "UnityAssetExplorer.App", "bin",
            configuration, "net10.0-windows");
        return Directory.Exists(candidate) ? candidate : string.Empty;
    }
}
