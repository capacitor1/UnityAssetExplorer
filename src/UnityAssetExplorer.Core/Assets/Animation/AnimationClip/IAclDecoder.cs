using UnityAssetExplorer.Core.IO;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Explicit host-owned codec capability. Inputs are borrowed; the returned sample reader is owned by the caller.</summary>
public interface IAclDecoder
{
    IAclDecodedSamples Decode(AclAnimationData data, AnimationClipStreamingData? streamingData,
        CancellationToken cancellationToken = default);

    /// <summary>Decodes one self-contained ACL compressed_tracks stream without a database or bulk source.</summary>
    IAclDecodedSamples DecodeTracks(IRandomAccessSource tracks, CancellationToken cancellationToken = default);

    /// <summary>
    /// Decodes a uniformly-sampled ACL 1.x clip (HSR MHYACLClip). This is a distinct native ABI
    /// from the database/compressed_tracks decoders above.
    /// </summary>
    IAclDecodedSamples DecodeUniformlySampled(IRandomAccessSource clip, CancellationToken cancellationToken = default);

    /// <summary>
    /// Decodes the original MHY uniformly-sampled clip ABI (Honkai Impact 3rd). It has the same
    /// encoded envelope as <see cref="DecodeUniformlySampled"/> but a different native library.
    /// </summary>
    IAclDecodedSamples DecodeUniformlySampledMhy(IRandomAccessSource clip,
        CancellationToken cancellationToken = default);
}

/// <summary>Complete decoded channels in serialized binding order, sampled frame by frame without a batch-wide matrix.</summary>
public interface IAclDecodedSamples : IDisposable
{
    uint ChannelCount { get; }
    uint SampleCount { get; }
    float SampleRate { get; }

    /// <summary>Writes exactly ChannelCount values and returns this frame's time. The destination is borrowed.</summary>
    float ReadFrame(uint sampleIndex, Span<float> destination, CancellationToken cancellationToken = default);
}
