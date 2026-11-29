using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

public enum AclAnimationStorage
{
    InlineClip,
    TracksAndDatabase,
    UniformlySampledClip,
    /// <summary>The original MHY uniformly-sampled clip ABI; channels precede streamed/dense data.</summary>
    UniformlySampledMhy,
    /// <summary>A transform compressed_tracks blob plus an independently compressed scalar float1f blob.</summary>
    SplitTransformScalarTracks,
}

/// <summary>Encoded tracks/database remain borrowed slices. Envelope metadata is not decoded animation data.</summary>
public sealed record AclAnimationData(
    IRandomAccessSource Tracks, uint CurveCount, IRandomAccessSource Database, ulong ScalarCurveCount,
    IReadOnlyList<AclAnimationTrackHeader> TrackHeaders, AclAnimationDatabaseHeader? DatabaseHeader)
{
    public AclAnimationStorage Storage { get; init; } = AclAnimationStorage.TracksAndDatabase;
    /// <summary>Scalar float1f compressed_tracks blob for split transform/scalar storage.</summary>
    public IRandomAccessSource? ScalarTracks { get; init; }
    public bool HasEncodedData => Tracks.Length != 0 || CurveCount != 0 || Database.Length != 0 ||
        ScalarCurveCount != 0 || ScalarTracks is { Length: > 0 };

    internal static NotSupportedException DecoderUnavailable()
        => new("ACL animation tracks/database decoding is not implemented. " +
               "The complete encoded regions and database-bulk reference are retained; no empty or raw ANIM is produced.");
}

/// <summary>Header-only identity; format version and algorithm bytes are retained without guessing a codec variant.</summary>
public readonly record struct AclAnimationTrackHeader(
    long Offset, uint Size, uint Hash, ushort Version, byte Algorithm, byte TrackType,
    uint TrackCount, uint SampleCount, float SampleRate, uint Miscellaneous);

/// <summary>The common database envelope and its declared external bulk sizes, not a decoded database.</summary>
public readonly record struct AclAnimationDatabaseHeader(
    uint Size, uint Hash, ushort Version, ushort Miscellaneous, uint MediumChunkCount,
    uint LowChunkCount, uint ClipCount, uint MediumBulkSize, uint LowBulkSize)
{
    public bool IsBulkInline => (Miscellaneous & 1) != 0;
    public long ExternalBulkSize => IsBulkInline ? 0 : ((MediumBulkSize + 3L) & ~3L) + LowBulkSize;
}
