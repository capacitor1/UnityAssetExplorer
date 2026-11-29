using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.Native.Assets.Animation.Acl;

/// <summary>Explicit local console-host/codec paths. Each request owns its one-shot worker and result cache.</summary>
public sealed record AclDecoderOptions
{
    public string LibraryPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "native", "win-x64", "AnimeStudio.ACL.DB.dll");
    /// <summary>Uniformly-sampled ACL 1.x decoder used by the HSR plugin.</summary>
    public string SrLibraryPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "native", "win-x64", "AnimeStudio.ACL.SR.dll");
    /// <summary>Legacy uniformly-sampled clip decoder used by the Honkai Impact 3rd plugin.</summary>
    public string MhyLibraryPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "native", "win-x64", "AnimeStudio.ACL.MHY.dll");
    /// <summary>Split transform/scalar decoder used by the ZZZ plugin.</summary>
    public string ZzzLibraryPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "native", "win-x64", "AnimeStudio.ACL.ZZZV2.dll");
    public string WorkerExecutablePath { get; init; } = Path.Combine(AppContext.BaseDirectory, "UnityAssetExplorer.AclWorker.exe");
    public IReadOnlyList<string> WorkerArguments { get; init; } = [];
    public CacheOptions Cache { get; init; } = new();
}
