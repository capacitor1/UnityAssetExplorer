namespace UnityAssetExplorer.Core.Assets.Common.Managed;

/// <summary>
/// Decompiled source for one MonoScript type, or the original stable reason it is unavailable.
/// The text is reconstructed from IL; it is never the original source file.
/// </summary>
public sealed record ManagedSourceResult(string? Source, string? Error)
{
    public bool IsAvailable => Source is not null;

    internal static ManagedSourceResult Unavailable(string error) => new(null, error);
}
