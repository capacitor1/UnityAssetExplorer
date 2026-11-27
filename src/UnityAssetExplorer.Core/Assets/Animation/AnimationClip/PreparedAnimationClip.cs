using System.Buffers.Binary;
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Only descriptors stay cached; keyframe arrays are released after preparing a clip.</summary>
internal sealed record PreparedAnimationClip(
    AssetEntry Entry, string Name, float Duration, float SampleRate, IRandomAccessSource Yaml,
    IRandomAccessSource Original, IReadOnlyList<PreparedAnimationCurve> Curves,
    IReadOnlyList<AnimationPPtrCurve> PointerCurves, int EventCount)
{
    public bool HasPreservedSerializedMetadata { get; init; }
    public int PointerCurveCount => PointerCurves.Count;
    public static PreparedAnimationClip Prepare(AssetEntry entry, Func<string, RoutedCacheStream> create,
        Func<RoutedCacheStream, IRandomAccessSource> complete,
        AnimationBindingNames names, CancellationToken ct)
        => Prepare(entry, create, complete, names, aclDecoder: null, warning: null, ct: ct);

    public static PreparedAnimationClip Prepare(AssetEntry entry, Func<string, RoutedCacheStream> create,
        Func<RoutedCacheStream, IRandomAccessSource> complete,
        AnimationBindingNames names, IAclDecoder? aclDecoder, Action<string>? warning = null,
        CancellationToken ct = default)
    {
        var parsed = AnimationClipView.Read(entry, ct);
        var decoded = AnimationCurveDecoder.Decode(parsed, aclDecoder, warning, ct);
        using var yamlStream = create("model-anim-yaml");
        using (var text = new StreamWriter(yamlStream, new System.Text.UTF8Encoding(false), 1 << 16, leaveOpen: true))
            AnimationClipYamlWriter.Write(text, decoded, names, entry.File, ct);
        var yaml = complete(yamlStream);
        using var output = create("model-anim-keys");
        var descriptors = new List<(AnimationCurveData Metadata, long Offset, int Count)>();
        {
            Span<byte> buffer = stackalloc byte[88];
            foreach (var curve in decoded.Curves)
            {
                var start = output.Position;
                foreach (var key in curve.Keys)
                {
                    ct.ThrowIfCancellationRequested();
                    BinaryPrimitives.WriteSingleLittleEndian(buffer, key.Time);
                    BinaryPrimitives.WriteInt32LittleEndian(buffer[4..], key.WeightedMode);
                    var offset = 8;
                    WriteVector(buffer, ref offset, key.Value); WriteVector(buffer, ref offset, key.InSlope);
                    WriteVector(buffer, ref offset, key.OutSlope); WriteVector(buffer, ref offset, key.InWeight);
                    WriteVector(buffer, ref offset, key.OutWeight);
                    output.Write(buffer);
                }
                descriptors.Add((curve with { Keys = [] }, start, curve.Keys.Count));
            }
        }
        var keys = complete(output);
        return new(entry, parsed.Name, parsed.Duration, parsed.SampleRate, yaml,
            parsed.OriginalSource!, descriptors.Select(d => new PreparedAnimationCurve(d.Metadata,
                keys.Slice(d.Offset, (long)d.Count * 88), d.Count)).ToArray(),
            decoded.PPtrCurves.Select(static p => p with { Keys = [] }).ToArray(), parsed.Events.Count)
        { HasPreservedSerializedMetadata = parsed.HasPreservedSerializedMetadata };
    }
    private static void WriteVector(Span<byte> buffer, ref int offset, Vector4 value)
    {
        for (var i = 0; i < 4; i++) { BinaryPrimitives.WriteSingleLittleEndian(buffer[offset..], value[i]); offset += 4; }
    }
}

internal sealed record PreparedAnimationCurve(AnimationCurveData Metadata, IRandomAccessSource Data, int Count)
{
    /// <summary>At most the currently bound curve(s), never the entire batch of clips, are hydrated.</summary>
    public AnimationCurveData Load(CancellationToken ct)
    {
        if (Data.Length != (long)Count * 88) throw new InvalidDataException("Prepared animation key data is truncated.");
        var keys = new AnimationCurveKey[ArrayCapacity.Length(Count)];
        var cursor = new SourceCursor(Data, 0, Data.Length, bufferSize: (int)Math.Min(Data.Length, 32768), cancellationToken: ct);
        for (var i = 0; i < keys.Length; i++)
        {
            var time = cursor.ReadSingle(); var mode = cursor.ReadInt32();
            var value = Read(cursor); var input = Read(cursor); var output = Read(cursor);
            keys[i] = new(time, value, input, output, mode, Read(cursor), Read(cursor));
        }
        return Metadata with { Keys = keys };
    }
    private static Vector4 Read(SourceCursor c) => new(c.ReadSingle(), c.ReadSingle(), c.ReadSingle(), c.ReadSingle());
}
