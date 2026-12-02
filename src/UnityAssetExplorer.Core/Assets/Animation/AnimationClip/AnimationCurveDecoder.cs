// Streamed coefficient semantics: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO.Buffers;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>
/// Linear-time streamed/dense/constant conversion. Scalar components retain independent sample
/// times and tangents; unlike the old converter, unrelated properties on one path never merge.
/// </summary>
public static class AnimationCurveDecoder
{
    public static DecodedAnimationClip Decode(AnimationClipData clip, CancellationToken cancellationToken = default)
        => Decode(clip, null, warning: null, cancellationToken: cancellationToken);

    public static DecodedAnimationClip Decode(AnimationClipData clip, IAclDecoder? aclDecoder,
        Action<string>? warning = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clip);
        cancellationToken.ThrowIfCancellationRequested();
        if (clip.Muscle is { QuantizedClip: { HasSamples: true } } quantizedMuscle &&
            quantizedMuscle.StreamedCurveCount == 0 && quantizedMuscle.DenseCurveCount == 0 &&
            quantizedMuscle.ConstantSamples.Length == 0)
        {
            // Quantized clips carry their samples in an undecoded per-curve packing. Ordinary
            // blocks are empty, so no channel can be produced without guessing that packing.
            throw QuantizedClipData.DecoderUnavailable();
        }

        if (clip.HasEncodedAnimation && clip.Muscle is { } encodedMuscle &&
            encodedMuscle.AclCompressedBuffer is not { HasEncodedTracks: true })
            ValidateChannelShape(clip.Bindings, encodedMuscle, cancellationToken);
        if (clip.HasEncodedAnimation && aclDecoder is null)
            throw clip.Muscle?.QuantizedClip is not null
                ? QuantizedClipData.DecoderUnavailable()
                : AclAnimationData.DecoderUnavailable();
        var curves = new List<AnimationCurveData>(clip.Curves);
        var pointers = new List<AnimationPPtrCurve>(clip.PPtrCurves);
        foreach (var packed in clip.CompressedRotations) curves.Add(packed.Decode(cancellationToken));
        if (clip.Muscle is { } muscle) DecodeMuscle(clip, muscle, curves, pointers, aclDecoder, warning, cancellationToken);
        return new(clip, curves.AsReadOnly(), pointers.AsReadOnly()) { EncodedCurvesDecoded = clip.HasEncodedAnimation };
    }

    private static void DecodeMuscle(
        AnimationClipData clip, AnimationMuscleData muscle, List<AnimationCurveData> output,
        List<AnimationPPtrCurve> pointers, IAclDecoder? aclDecoder, Action<string>? warning,
        CancellationToken cancellationToken)
    {
        if (muscle.AclCompressedBuffer is { HasEncodedTracks: true } compressed)
        {
            DecodeCompressedTracks(clip, compressed, output, pointers, aclDecoder, cancellationToken);
            return;
        }
        var channelCount = ValidateChannelShape(clip.Bindings, muscle, cancellationToken);
        var channels = new List<AnimationCurveKey>?[ArrayCapacity.Length(channelCount)];
        var encodedCount = muscle.Acl?.CurveCount ?? 0;
        var uniformlySampledSr = muscle.Acl is { Storage: AclAnimationStorage.UniformlySampledClip };
        var uniformlySampledMhy = muscle.Acl is { Storage: AclAnimationStorage.UniformlySampledMhy };
        var uniformlySampled = uniformlySampledSr || uniformlySampledMhy;
        // HSR's uniformly-sampled clip places ACL after streamed/dense. The legacy MHY clip
        // (Honkai Impact 3rd) places ACL first, so its offsets are the ordinary non-uniform ones.
        var streamedStart = uniformlySampledSr ? 0 : checked((int)encodedCount);
        var denseStart = uniformlySampledSr
            ? checked((int)muscle.StreamedCurveCount)
            : checked((int)encodedCount + (int)muscle.StreamedCurveCount);
        var aclStart = uniformlySampledSr ? checked(denseStart + (int)muscle.DenseCurveCount) : 0;
        var constantStart = uniformlySampledSr
            ? checked((int)aclStart + (int)encodedCount)
            : checked((int)encodedCount + (int)muscle.StreamedCurveCount + (int)muscle.DenseCurveCount);
        if (clip.HasEncodedAnimation)
        {
            if (muscle.Acl is null || aclDecoder is null) throw AclAnimationData.DecoderUnavailable();
            using var decoded = uniformlySampledMhy
                ? aclDecoder.DecodeUniformlySampledMhy(muscle.Acl.Tracks, cancellationToken)
                : uniformlySampledSr
                    ? aclDecoder.DecodeUniformlySampled(muscle.Acl.Tracks, cancellationToken)
                    : aclDecoder.Decode(muscle.Acl, clip.StreamData, cancellationToken);
            if (decoded.ChannelCount != encodedCount || decoded.SampleCount == 0 ||
                !float.IsFinite(decoded.SampleRate) || decoded.SampleRate <= 0)
                throw new InvalidDataException("ACL decoder output does not match the clip's encoded channels/sample metadata.");
            var values = new float[ArrayCapacity.Length(encodedCount)];
            var previousTime = float.NegativeInfinity;
            for (uint frame = 0; frame < decoded.SampleCount; frame++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var time = decoded.ReadFrame(frame, values, cancellationToken);
                if (!float.IsFinite(time) || time < 0 || time <= previousTime)
                    throw new InvalidDataException("ACL decoder frame times must be finite, nonnegative and increasing.");
                for (var channel = 0; channel < values.Length; channel++)
                {
                    if (!float.IsFinite(values[channel])) throw new InvalidDataException("ACL decoder returned a non-finite sample.");
                    Add(channels, aclStart + channel, new(time, new(values[channel], 0, 0, 0), default, default));
                }
                previousTime = time;
            }
        }
        ReadStreamed(muscle, channels, streamedStart, warning, cancellationToken);
        var dense = new SourceCursor(muscle.DenseSamples, 0, muscle.DenseSamples.Length,
            muscle.Order, bufferSize: (int)Math.Min(muscle.DenseSamples.Length, 32768), cancellationToken: cancellationToken);
        // A clip can serialize frame count/rate with no dense channels; its begin time may be a
        // tiny negative value. With nothing to bind there is no sample and nothing to validate.
        for (var frame = 0; frame < muscle.DenseFrameCount && muscle.DenseCurveCount > 0; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var time = (float)(muscle.DenseBeginTime + (double)frame / muscle.DenseSampleRate);
            if (!float.IsFinite(time) || time < 0) throw new InvalidDataException("Invalid dense sample time.");
            for (var channel = 0; channel < muscle.DenseCurveCount; channel++)
                Add(channels, checked(denseStart + (int)channel),
                    new(time, new(dense.ReadSingle(), 0, 0, 0), default, default));
        }
        var constant = new SourceCursor(muscle.ConstantSamples, 0, muscle.ConstantSamples.Length,
            muscle.Order, bufferSize: (int)Math.Min(muscle.ConstantSamples.Length, 32768), cancellationToken: cancellationToken);
        var constantCount = checked((int)(constant.Length / 4));
        for (var channel = 0; channel < constantCount; channel++)
        {
            var value = new Vector4(constant.ReadSingle(), 0, 0, 0);
            // A constant channel is held across the clip's own start/stop interval; using 0 as the
            // first key invents a value before StartTime and can collide with streamed keys.
            var start = muscle.Settings.StartTime;
            Add(channels, constantStart + channel, new(start, value, default, default));
            if (muscle.Settings.StopTime > start)
                Add(channels, constantStart + channel, new(muscle.Settings.StopTime, value, default, default));
        }
        var offset = 0;
        foreach (var binding in clip.Bindings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var component = 0; component < binding.Dimension; component++)
            {
                var channelIndex = offset + component;
                var keys = channels[channelIndex];
                if (keys is null || keys.Count == 0)
                    throw new InvalidDataException($"Animation channel {channelIndex} has a binding but no samples.");
                if (binding.IsPPtrCurve)
                {
                    var pointerKeys = new AnimationPPtrKey[keys.Count];
                    for (var i = 0; i < keys.Count; i++)
                    {
                        var value = keys[i].Value.X;
                        if (!float.IsFinite(value) || value < 0 || value != MathF.Truncate(value) ||
                            value >= clip.PPtrCurveMapping.Count)
                            throw new InvalidDataException("Animation PPtr sample is outside the clip's pointer mapping.");
                        pointerKeys[i] = new(keys[i].Time, clip.PPtrCurveMapping[(int)value]);
                    }
                    pointers.Add(new(null, binding.Path, null, binding.Attribute, binding.TypeId,
                        binding.Script, binding.CustomType, 0, pointerKeys));
                }
                else
                {
                    output.Add(new()
                    {
                        Kind = AnimationCurveKind.Float, PathHash = binding.Path, Attribute = binding.Attribute,
                        ClassId = binding.TypeId, Script = binding.Script, CustomType = binding.CustomType,
                        IsIntCurve = binding.IsIntCurve, Keys = keys.AsReadOnly(),
                        Version = clip.Version,
                        Component = binding.Dimension > 1 ? component : -1,
                        Property = binding.TypeId == 4 && binding.Attribute is >= 1 and <= 4
                            ? TransformProperty(binding.Attribute, component) : null,
                        LinearSamples = uniformlySampled
                            ? ((channelIndex >= aclStart && channelIndex < aclStart + encodedCount) ||
                               (channelIndex >= denseStart && channelIndex < denseStart + muscle.DenseCurveCount))
                            : (channelIndex < encodedCount ||
                               (channelIndex >= (long)encodedCount + muscle.StreamedCurveCount &&
                                channelIndex < (long)encodedCount + muscle.StreamedCurveCount + muscle.DenseCurveCount)),
                    });
                }
            }
            offset += binding.Dimension;
        }
    }

    private static void DecodeTransformFrames(IAclDecodedSamples transform, float[] values,
        IReadOnlyList<AnimationClipBinding> bindings, int[] bindingTrack, int[] bindingChannel,
        List<AnimationCurveKey>?[] channels, CancellationToken cancellationToken)
    {
        var previousTime = float.NegativeInfinity;
        for (uint frame = 0; frame < transform.SampleCount; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var time = transform.ReadFrame(frame, values, cancellationToken);
            if (!float.IsFinite(time) || time < 0 || time <= previousTime)
                throw new InvalidDataException("ACL transform frame times must be finite, nonnegative and increasing.");
            previousTime = time;
            for (var i = 0; i < bindings.Count; i++)
            {
                if (bindingTrack[i] < 0) continue;
                var binding = bindings[i];
                var source = binding.Attribute switch
                {
                    1 => 4,
                    2 => 0,
                    3 => 7,
                    _ => throw new InvalidDataException("Unknown ACL transform attribute."),
                };
                for (var component = 0; component < binding.Dimension; component++)
                {
                    var value = values[bindingTrack[i] * 10 + source + component];
                    if (!float.IsFinite(value)) throw new InvalidDataException("ACL transform sample is not finite.");
                    Add(channels, bindingChannel[i] + component,
                        new(time, new Vector4(value, 0, 0, 0), default, default));
                }
            }
        }
    }

    private static void DecodeCompressedTracks(
        AnimationClipData clip, AnimationAclCompressedBuffer compressed,
        List<AnimationCurveData> output, List<AnimationPPtrCurve> pointers,
        IAclDecoder? aclDecoder, CancellationToken cancellationToken)
    {
        if (aclDecoder is null) throw AclAnimationData.DecoderUnavailable();
        var bindings = clip.Bindings;
        var bindingChannel = new int[bindings.Count];
        var bindingTrack = new int[bindings.Count];
        var bindingFloat = new int[bindings.Count];
        Array.Fill(bindingTrack, -1);
        Array.Fill(bindingFloat, -1);
        var trackPaths = new List<uint>();
        var trackIndexByPath = new Dictionary<uint, int>();
        var floatBindings = new List<int>();
        var channelOffset = 0;
        for (var i = 0; i < bindings.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var binding = bindings[i];
            if (binding.IsSerializeReferenceCurve)
                throw new NotSupportedException("SerializeReference animation binding resolution is not implemented.");
            bindingChannel[i] = channelOffset;
            if (binding.TypeId == 4 && binding.Attribute is 1 or 2 or 3)
            {
                if (!trackIndexByPath.TryGetValue(binding.Path, out var track))
                {
                    track = trackPaths.Count;
                    trackIndexByPath.Add(binding.Path, track);
                    trackPaths.Add(binding.Path);
                }
                bindingTrack[i] = track;
            }
            else if (binding.TypeId == 4 && binding.Attribute == 4)
                throw new NotSupportedException("ACL transform tracks do not provide Euler curves; quaternion rotation is retained.");
            else
            {
                bindingFloat[i] = floatBindings.Count;
                floatBindings.Add(i);
            }
            channelOffset = checked(channelOffset + binding.Dimension);
        }

        using var transform = aclDecoder.DecodeTracks(compressed.TransformTracks, cancellationToken);
        if (transform.ChannelCount % 10 != 0)
            throw new InvalidDataException("ACL transform tracks do not contain complete quaternion/translation/scale groups.");
        var transformTrackCount = checked((int)(transform.ChannelCount / 10));
        if (transformTrackCount != trackPaths.Count)
            throw new InvalidDataException($"ACL transform tracks describe {transformTrackCount} transforms; bindings name {trackPaths.Count}.");
        if (transform.SampleCount == 0 || !float.IsFinite(transform.SampleRate) || transform.SampleRate <= 0)
            throw new InvalidDataException("ACL transform tracks have no samples or an invalid sample rate.");
        var channels = new List<AnimationCurveKey>?[channelOffset];
        var transformValues = new float[checked((int)transform.ChannelCount)];
        DecodeTransformFrames(transform, transformValues, bindings, bindingTrack, bindingChannel, channels,
            cancellationToken);

        if (compressed.FloatTracks.Length == 0)
        {
            if (floatBindings.Count != 0)
                throw new InvalidDataException("Animation bindings contain float curves but the compressed buffer has no float track stream.");
        }
        else if (floatBindings.Count != 0)
        {
            using var floatSamples = aclDecoder.DecodeTracks(compressed.FloatTracks, cancellationToken);
            if (floatSamples.ChannelCount != floatBindings.Count)
                throw new InvalidDataException($"ACL float tracks describe {floatSamples.ChannelCount} curves; bindings name {floatBindings.Count}.");
            if (floatSamples.SampleCount == 0 || !float.IsFinite(floatSamples.SampleRate) || floatSamples.SampleRate <= 0)
                throw new InvalidDataException("ACL float tracks have no samples or an invalid sample rate.");
            var floatValues = new float[checked((int)floatSamples.ChannelCount)];
            var previousTime = float.NegativeInfinity;
            for (uint frame = 0; frame < floatSamples.SampleCount; frame++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var time = floatSamples.ReadFrame(frame, floatValues, cancellationToken);
                if (!float.IsFinite(time) || time < 0 || time <= previousTime)
                    throw new InvalidDataException("ACL float frame times must be finite, nonnegative and increasing.");
                previousTime = time;
                for (var i = 0; i < bindings.Count; i++)
                {
                    if (bindingFloat[i] < 0) continue;
                    var value = floatValues[bindingFloat[i]];
                    if (!float.IsFinite(value)) throw new InvalidDataException("ACL float sample is not finite.");
                    Add(channels, bindingChannel[i], new(time, new Vector4(value, 0, 0, 0), default, default));
                }
            }
        }

        var offset = 0;
        foreach (var binding in bindings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var component = 0; component < binding.Dimension; component++)
            {
                var keys = channels[offset + component]
                    ?? throw new InvalidDataException($"Animation channel {offset + component} has a binding but no samples.");
                if (binding.IsPPtrCurve)
                {
                    var pointerKeys = new AnimationPPtrKey[keys.Count];
                    for (var i = 0; i < keys.Count; i++)
                    {
                        var value = keys[i].Value.X;
                        if (!float.IsFinite(value) || value < 0 || value != MathF.Truncate(value) ||
                            value >= clip.PPtrCurveMapping.Count)
                            throw new InvalidDataException("Animation PPtr sample is outside the clip's pointer mapping.");
                        pointerKeys[i] = new(keys[i].Time, clip.PPtrCurveMapping[(int)value]);
                    }
                    pointers.Add(new(null, binding.Path, null, binding.Attribute, binding.TypeId,
                        binding.Script, binding.CustomType, 0, pointerKeys));
                }
                else
                {
                    output.Add(new()
                    {
                        Kind = AnimationCurveKind.Float, PathHash = binding.Path, Attribute = binding.Attribute,
                        ClassId = binding.TypeId, Script = binding.Script, CustomType = binding.CustomType,
                        IsIntCurve = binding.IsIntCurve, Keys = keys.AsReadOnly(), Version = clip.Version,
                        Component = binding.Dimension > 1 ? component : -1,
                        Property = binding.TypeId == 4 && binding.Attribute is >= 1 and <= 4
                            ? TransformProperty(binding.Attribute, component) : null,
                        LinearSamples = true,
                    });
                }
            }
            offset += binding.Dimension;
        }
    }

    internal static long ValidateChannelShape(IReadOnlyList<AnimationClipBinding> bindings, AnimationMuscleData muscle,
        CancellationToken cancellationToken = default)
    {
        long channelCount = 0;
        foreach (var binding in bindings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            channelCount = checked(channelCount + binding.Dimension);
        }
        if (muscle.StreamedCurveCount < 0 || muscle.ConstantSamples.Length % 4 != 0)
            throw new InvalidDataException("Invalid streamed channel count or incomplete constant sample.");
        var samples = (UInt128)(ulong)muscle.StreamedCurveCount + muscle.DenseCurveCount +
            (ulong)(muscle.ConstantSamples.Length / 4) + (muscle.Acl?.CurveCount ?? 0);
        if ((UInt128)channelCount != samples)
            throw new InvalidDataException($"Animation bindings describe {channelCount} channels, blocks contain {samples}.");
        return channelCount;
    }

    private static string TransformProperty(uint attribute, int component)
        => (attribute switch { 1 => "m_LocalPosition", 2 => "m_LocalRotation", 3 => "m_LocalScale",
            4 => "localEulerAnglesRaw", _ => throw new InvalidDataException("Unknown transform binding.") }) +
            "." + "xyzw"[component];

    private static void ReadStreamed(
        AnimationMuscleData muscle, List<AnimationCurveKey>?[] channels, int channelOffset,
        Action<string>? warning, CancellationToken cancellationToken)
    {
        var cursor = new SourceCursor(muscle.Streamed, 0, muscle.Streamed.Length,
            muscle.Order, bufferSize: (int)Math.Min(muscle.Streamed.Length, 32768), cancellationToken: cancellationToken);
        // One prior key per channel, not an O(frames² × channels) backwards scan.
        var previous = new PriorKey[ArrayCapacity.Length(muscle.StreamedCurveCount)];
        var previousTime = float.NegativeInfinity;
        var sentinelWarned = false;
        long frameOrdinal = 0;
        while (cursor.Remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var time = cursor.ReadSingle();
            // Unity's streamed clip starts with a NaN time sentinel. It is a normal marker frame,
            // not corrupt data; surface it once and continue with the following real frames.
            var sentinel = float.IsNaN(time);
            if (!sentinel && time < previousTime)
                throw new InvalidDataException("Streamed animation frame times are not ordered.");
            var count = cursor.ReadCount(20);
            frameOrdinal++;
            if (sentinel)
            {
                if (!sentinelWarned)
                {
                    sentinelWarned = true;
                    warning?.Invoke("Streamed animation contains a NaN time sentinel; the marker frame was skipped and decoding continued.");
                }
                cursor.Skip((long)count * 20);
                continue;
            }
            for (var i = 0; i < count; i++)
            {
                var index = cursor.ReadInt32();
                var a = cursor.ReadSingle();
                var b = cursor.ReadSingle();
                var c = cursor.ReadSingle();
                var value = cursor.ReadSingle();
                if (index < 0 || index >= muscle.StreamedCurveCount || previous[index].FrameOrdinal == frameOrdinal)
                    throw new InvalidDataException("Streamed animation contains an invalid or repeated channel index.");
                var prior = previous[index];
                if (float.IsFinite(time) && time >= 0)
                {
                    var slope = 0f;
                    if (prior.Seen && float.IsFinite(prior.Time) && time > prior.Time)
                    {
                        var delta = (double)time - prior.Time;
                        slope = prior.A == 0 && prior.B == 0 && prior.C == 0 ? float.PositiveInfinity :
                            (float)((3 * ((double)value - prior.Value) - 2 * prior.C * delta - prior.B * delta * delta) / delta);
                    }
                    var outSlope = a == 0 && b == 0 && c == 0 ? float.PositiveInfinity : c;
                    Add(channels, checked(channelOffset + index), new(time, new(value, 0, 0, 0), new(slope, 0, 0, 0), new(outSlope, 0, 0, 0)));
                }
                previous[index] = new(true, time, a, b, c, value, frameOrdinal);
            }
            previousTime = time;
        }
    }

    private static void Add(List<AnimationCurveKey>?[] curves, int index, AnimationCurveKey key)
    {
        var keys = curves[index] ??= [];
        if (keys.Count > 0 && key.Time <= keys[^1].Time)
            throw new InvalidDataException("Animation channel sample times must be strictly increasing.");
        keys.Add(key);
    }

    private readonly record struct PriorKey(bool Seen, float Time, float A, float B, float C, float Value, long FrameOrdinal);
}
