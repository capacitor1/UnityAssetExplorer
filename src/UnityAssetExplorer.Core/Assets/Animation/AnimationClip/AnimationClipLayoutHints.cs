namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Explicit physical layout facts; the reader never selects an engine by name or failure.</summary>
public static class AnimationClipLayoutHints
{
    /// <summary>A high-bit muscle marker selects a separately sized, relative-offset muscle structure; zero omits it.</summary>
    public const string HasSizeTaggedMuscleClip = "animationClip.hasSizeTaggedMuscleClip";

    /// <summary>The inline muscle's Clip structure contains an aligned encoded byte array and a UInt32 channel count.</summary>
    public const string HasInlineAclClip = "animationClip.hasInlineAclClip";

    /// <summary>
    /// The inline ACL clip is the legacy MHY uniformly-sampled form: an aligned encoded byte array
    /// and a UInt32 channel count, decoded by the MHY ABI rather than the GI database decoder.
    /// </summary>
    public const string HasMhyInlineAclClip = "animationClip.hasMhyInlineAclClip";

    /// <summary>Declared opaque bytes after a zero-muscle object's events, not permission to skip arbitrary remaining data.</summary>
    public const string ZeroMuscleOpaqueTrailerSize = "animationClip.zeroMuscleOpaqueTrailerSize";

    /// <summary>An extra transfer-compressed boolean is serialized immediately after <c>m_Compressed</c>.</summary>
    public const string HasTransferCompressed = "animationClip.hasTransferCompressed";

    /// <summary>
    /// The dense clip carries an alternate encoded byte buffer after its sample array, followed
    /// by four value factors and four curve-group counts.
    /// </summary>
    public const string HasAlternateDenseBuffer = "animationClip.hasAlternateDenseBuffer";

    /// <summary>An Int32 alternate encoding type is serialized immediately after <c>m_WrapMode</c>.</summary>
    public const string HasAlternateTypeAfterWrapMode = "animationClip.hasAlternateTypeAfterWrapMode";

    /// <summary>A plugin-owned compressed auxiliary buffer follows the binding table.</summary>
    public const string HasAuxiliaryCompressedBuffer = "animationClip.hasAuxiliaryCompressedBuffer";

    /// <summary>A clip-tag/transition tail follows the event list.</summary>
    public const string HasClipTransitionTail = "animationClip.hasClipTransitionTail";

    /// <summary>Each animation event serializes an extra Int32 hash-code type after its message options.</summary>
    public const string HasEventHashCodeType = "animationClip.hasEventHashCodeType";

    /// <summary>An Endfield-style compressed transform/root/float ACL buffer follows the binding table.</summary>
    public const string HasAclCompressedBuffer = "animationClip.hasAclCompressedBuffer";

    /// <summary>
    /// The dense clip is followed by a 32-bit word count, that many encoded bytes (aligned), and
    /// two UInt32 channel counts. The bytes stay opaque; they are not decoded as ordinary samples.
    /// </summary>
    public const string HasDenseEncodedClip = "animationClip.hasDenseEncodedClip";

    /// <summary>
    /// A byte array, an animation-binding array, and two range floats are serialized after the
    /// muscle clip and before the standard binding table. The array is not padded before its count.
    /// </summary>
    public const string HasInlineEncodedClipTail = "animationClip.hasInlineEncodedClipTail";

    /// <summary>The muscle clip's <c>m_IndexArray</c> elements are Int16 instead of Int32.</summary>
    public const string HasShortIndexArray = "animationClip.hasShortIndexArray";

    /// <summary>Declared opaque bytes after an inline-encoded tail's event list; not an inferred field.</summary>
    public const string InlineEncodedClipTailOpaqueTrailerSize =
        "animationClip.inlineEncodedClipTailOpaqueTrailerSize";

    /// <summary>An extra UInt8 reduced-delta flag follows the muscle keep/height flags.</summary>
    public const string HasReducedDeltaValue = "animationClip.hasReducedDeltaValue";

    /// <summary>
    /// The inline ACL entry is a byte array holding a 16-byte-aligned transform compressed_tracks
    /// blob followed by a scalar compressed_tracks blob, then a curve count and a database metadata
    /// byte array. The two blobs are decoded as separate transform/scalar streams.
    /// </summary>
    public const string HasSplitTransformScalarAcl = "animationClip.hasSplitTransformScalarAcl";

    /// <summary>
    /// The muscle clip's <c>Clip</c> struct carries a <c>m_QuantizedClip</c> between its constant
    /// clip and its timing fields. Its scalar header and byte array are consumed as opaque data;
    /// the ordinary streamed/dense/constant samples remain the decoded source.
    /// </summary>
    public const string HasQuantizedClip = "animationClip.hasQuantizedClip";

    /// <summary>
    /// The muscle clip's <c>Clip</c> struct carries a <c>m_PredictClip</c> after the quantized clip
    /// (or after the constant clip when no quantized clip exists). Consumed as opaque data.
    /// </summary>
    public const string HasPredictClip = "animationClip.hasPredictClip";

    /// <summary>A StreamingInfo block is serialized after the event list even without a relative muscle.</summary>
    public const string HasStreamingInfo = "animationClip.hasStreamingInfo";

    /// <summary>
    /// A plugin-owned ACL header follows the muscle clip and precedes the binding table:
    /// <c>m_AclFormatVersion</c>/<c>m_AclFlags</c>/<c>m_AclTrackCount</c>/<c>m_AclSampleCount</c>
    /// (UInt32), <c>m_AclSampleRate</c> (float), then the <c>m_AclBlob</c> and
    /// <c>m_AclTrackPathHashes</c> byte arrays. Only the fixed header is consumed here; the two
    /// arrays are preserved verbatim rather than decoded.
    /// </summary>
    public const string HasMuscleAclHeader = "animationClip.hasMuscleAclHeader";
}
