using System.Collections.Frozen;
using UnityAssetExplorer.Core.Formats.TypeTree;

namespace UnityAssetExplorer.Core.Formats.SerializedFile;

/// <summary>A named class-id codec applied before reading class-dependent metadata fields.</summary>
public interface IClassIdDecoder
{
    string Name { get; }
    int Decode(int value, SerializedFileHeader header);
}

/// <summary>Explicit metadata policy; no game names or ids are interpreted by the format reader.</summary>
public sealed record SerializedFileReadOptions
{
    public static SerializedFileReadOptions Default { get; } = new();
    public string? UnityVersionOverride { get; init; }
    public int? TargetPlatformOverride { get; init; }
    public int? NoTargetPlatformOverride { get; init; }
    public IClassIdDecoder? ClassIdDecoder { get; init; }
    public IReadOnlyDictionary<int, string> TypeNames { get; init; } = FrozenDictionary<int, string>.Empty;
    public IReadOnlySet<int> LeadingNamedTypes { get; init; } = FrozenSet<int>.Empty;
    /// <summary>Optional session-wide interning pool for repeated serialized TypeTrees.</summary>
    public TypeTreeCache? TypeTreeCache { get; init; }
}
