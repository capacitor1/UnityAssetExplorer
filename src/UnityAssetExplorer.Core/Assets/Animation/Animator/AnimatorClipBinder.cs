using System.Buffers.Binary;
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Animation.Common;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.Animator;

/// <summary>Per-Animator target binding, with complete ANIM/raw preservation for non-glTF properties.</summary>
internal static class AnimatorClipBinder
{
    public static GltfScene Bind(GltfScene model, HierarchyPathIndex paths, IReadOnlyList<AssetEntry> clips,
        ModelExportResources resources, CancellationToken ct)
    {
        resources.PrepareClips(clips, ct);
        var animations = new List<GltfAnimation>();
        var attachments = new List<GltfClipAttachment>();
        foreach (var entry in clips)
        {
            ct.ThrowIfCancellationRequested();
            var clip = resources.Clip(entry);
            var bindings = new List<GltfUnityCurveBinding>();
            var groups = new Dictionary<HierarchyNode, Dictionary<string, Group>>(ReferenceEqualityComparer.Instance);
            foreach (var prepared in clip.Curves)
            {
                var meta = prepared.Metadata;
                var node = paths.Find(meta);
                if (meta.ClassId == 137 && node is not null && model.MeshAttachments.TryGetValue(node, out var attachment))
                    node = attachment;
                var property = paths.BindingNames.Property(meta);
                var path = paths.BindingNames.Path(meta);
                if (node is not null && model.NodeMeshes.TryGetValue(node, out var mesh) && mesh.Geometry is { } geometry)
                {
                    if (MorphPropertyNames(geometry) is { } morphNames && morphNames.TryGetValue(meta.Attribute, out var morphProperty))
                        property = morphProperty;
                }
                var bindingIndex = bindings.Count;
                bindings.Add(new(node, path, property, meta.ClassId, meta.PathHash, meta.Attribute, meta.CustomType, false));
                if (node is null)
                { resources.Report(entry, $"Animation target '{path}' is absent or ambiguous."); continue; }
                var target = Target(meta, property);
                if (target is null || prepared.Count == 0) continue;
                if (!groups.TryGetValue(node, out var nodeGroups)) { nodeGroups = new(StringComparer.Ordinal); groups.Add(node, nodeGroups); }
                if (!nodeGroups.TryGetValue(target.Value.Path, out var group))
                { group = new(node, target.Value.Path); nodeGroups.Add(target.Value.Path, group); }
                group.Curves.Add((prepared, target.Value.Axis, property, bindingIndex, target.Value.Euler));
            }
            var channels = new List<GltfAnimationChannel>();
            foreach (var nodeGroups in groups.Values)
                foreach (var group in nodeGroups.Values)
                {
                    var channel = PrepareChannel(group, clip, model, resources, bindings, ct);
                    if (channel is not null) channels.Add(channel);
                }
            foreach (var pointer in clip.PointerCurves)
            {
                var meta = new AnimationCurveData { Kind = AnimationCurveKind.Float, Path = pointer.Path,
                    PathHash = pointer.PathHash, Property = pointer.Property, Attribute = pointer.Attribute,
                    ClassId = pointer.ClassId, CustomType = pointer.CustomType, Keys = [] };
                bindings.Add(new(paths.Find(meta), paths.BindingNames.Path(meta), paths.BindingNames.Property(meta),
                    meta.ClassId, meta.PathHash, meta.Attribute, meta.CustomType, false));
            }
            if (channels.Count > 0) animations.Add(new(clip.Name, channels.AsReadOnly()));
            var nonPlayable = bindings.Count(static b => !b.Playable) + clip.EventCount;
            if (nonPlayable > 0)
                resources.Report(entry, $"{nonPlayable} Unity property/PPtr/event bindings are preserved in ANIM and serialized BIN data; standard glTF cannot play them.");
            attachments.Add(new(entry, clip.Name, clip.Yaml, clip.Original, bindings.AsReadOnly()));
        }
        return new(model.Root, model.Meshes, model.NodeMeshes, model.Materials)
        {
            Skins = model.Skins, NodeSkins = model.NodeSkins, NodeWeights = model.NodeWeights,
            ExtraRoots = model.ExtraRoots, MeshAttachments = model.MeshAttachments,
            Animations = animations.AsReadOnly(), AnimationClips = attachments.AsReadOnly(),
        };
    }

    private static float[] MergeSortedTimes(List<float> sortedKeys, float[] frameTimes)
    {
        // Both inputs are already nondecreasing; a linear merge replaces tree insertion and dedups.
        var result = new List<float>(sortedKeys.Count + frameTimes.Length);
        var k = 0;
        var f = 0;
        while (k < sortedKeys.Count || f < frameTimes.Length)
        {
            float value;
            if (f >= frameTimes.Length || (k < sortedKeys.Count && sortedKeys[k] <= frameTimes[f])) value = sortedKeys[k++];
            else value = frameTimes[f++];
            if (result.Count == 0 || result[^1] != value) result.Add(value);
        }
        return result.ToArray();
    }

    private static Dictionary<uint, string>? MorphPropertyNames(PreparedGltfGeometry geometry)
    {
        if (geometry.MorphChannels.Count == 0) return null;
        var names = new Dictionary<uint, string>(geometry.MorphChannels.Count);
        foreach (var channel in geometry.MorphChannels)
        {
            var property = "blendShape." + channel.Name;
            names.TryAdd(channel.Hash, property);
            names.TryAdd(AnimationHash.Compute(property), property);
        }
        return names;
    }

    private static HashSet<string> MorphProperties(PreparedGltfGeometry geometry)
    {
        var properties = new HashSet<string>(geometry.MorphChannels.Count, StringComparer.Ordinal);
        foreach (var channel in geometry.MorphChannels) properties.Add("blendShape." + channel.Name);
        return properties;
    }

    private static (string Path, int Axis, bool Euler)? Target(AnimationCurveData curve, string property)
    {
        if (curve.ClassId is 4 or 224)
        {
            if (curve.Kind != AnimationCurveKind.Float)
                return curve.Kind switch { AnimationCurveKind.Position => ("translation", -1, false),
                    AnimationCurveKind.Rotation => ("rotation", -1, false), AnimationCurveKind.Euler => ("rotation", -1, true),
                    AnimationCurveKind.Scale => ("scale", -1, false), _ => null };
            var dot = property.LastIndexOf('.');
            if (dot < 0 || dot + 2 != property.Length) return null;
            var axis = "xyzw".IndexOf(property[^1]);
            if (axis < 0) return null;
            var name = property[..dot];
            return name switch { "m_LocalPosition" => ("translation", axis, false), "m_LocalScale" => ("scale", axis, false),
                "m_LocalRotation" => ("rotation", axis, false), "localEulerAnglesRaw" or "m_LocalEulerAngles" => ("rotation", axis, true), _ => null };
        }
        if (curve.ClassId == 137 && (property.StartsWith("blendShape.", StringComparison.Ordinal) || curve.CustomType == 20))
            return ("weights", 0, false);
        return null;
    }

    private static GltfAnimationChannel? PrepareChannel(Group group, PreparedAnimationClip clip, GltfScene model,
        ModelExportResources resources, List<GltfUnityCurveBinding> bindings, CancellationToken ct)
    {
        var curves = new List<(AnimationCurveData Curve, int Axis, string Property, int Binding, bool Euler)>();
        var hasQuaternion = group.Curves.Any(static c => !c.Euler);
        foreach (var item in group.Curves)
        {
            if (group.Path == "rotation" && hasQuaternion && item.Euler) continue;
            curves.Add((item.Curve.Load(ct), item.Axis, item.Property, item.Binding, item.Euler));
        }
        if (curves.Count == 0) return null;
        var direct = curves.FindIndex(static c => c.Axis == -1);
        if (direct >= 0)
        {
            var value = curves[direct];
            curves.Clear(); curves.Add(value); // Runtime scalar mirrors are not a second take/channel.
        }
        PreparedGltfGeometry? geometry = null;
        if (group.Path == "weights")
        {
            if (!model.NodeMeshes.TryGetValue(group.Node, out var mesh) || mesh.Geometry is not { Targets.Count: > 0 })
                return null;
            geometry = mesh.Geometry;
            var morphNames = MorphProperties(geometry);
            curves.RemoveAll(c => !morphNames.Contains(c.Property));
            if (curves.Count == 0) return null;
        }
        var cubic = direct >= 0 && curves.Count == 1 && !curves[0].Euler && !curves[0].Curve.LinearSamples &&
            curves[0].Curve.Keys.All(static k => k.WeightedMode == 0 && FiniteSlopes(k));
        // Keyed times are collected in a list and merged with the evenly spaced sample times once,
        // instead of paying a tree node allocation per sampled frame.
        var keyTimes = new List<float>(64) { 0, clip.Duration };
        foreach (var item in curves)
        {
            foreach (var key in item.Curve.Keys)
            {
                keyTimes.Add(key.Time);
                if (!FiniteSlopes(key) && key.Time > 0) keyTimes.Add(MathF.BitDecrement(key.Time));
            }
        }
        keyTimes.Sort();
        var frameTimes = Array.Empty<float>();
        if (!cubic)
        {
            var frames = Math.Ceiling((double)clip.Duration * clip.SampleRate);
            if (!double.IsFinite(frames) || frames > long.MaxValue)
                throw new InvalidDataException("Animation sampling times cannot be represented.");
            frameTimes = new float[ArrayCapacity.Length((long)frames)];
            for (long i = 1; i < (long)frames; i++)
            { if ((i & 1023) == 0) ct.ThrowIfCancellationRequested(); frameTimes[(int)i] = (float)(i / (double)clip.SampleRate); }
        }
        var times = MergeSortedTimes(keyTimes, frameTimes);
        if (times.Any(static t => !float.IsFinite(t) || t < 0)) throw new InvalidDataException("Animation contains invalid key times.");
        using var output = resources.CreateDataWriter("model-animation-track");
        var dimension = group.Path == "weights" ? geometry!.Targets.Count : group.Path == "rotation" ? 4 : 3;
        var components = group.Path == "weights" ? 1 : dimension;
        var interpolation = cubic ? "CUBICSPLINE" : "LINEAR";
        long valueOffset;
        {
            GltfArrayWriter.Floats(output, times, 1, 1, times.Length, GltfFloatConversion.None, ct);
            valueOffset = output.Position;
            if (group.Path == "weights") WriteMorph(output, curves, times, geometry!, model, group.Node, ct);
            else WriteTransform(output, curves, times, group, cubic, ct);
        }
        var source = resources.CompleteData(output);
        var timeData = new GltfAccessorData(source.Slice(0, valueOffset), times.Length, "SCALAR", Min: [times[0]], Max: [times[^1]]);
        var valueCount = checked((long)times.Length * (cubic ? 3 : 1) * (group.Path == "weights" ? dimension : 1));
        var valueData = new GltfAccessorData(source.Slice(valueOffset, source.Length - valueOffset),
            Core.IO.Buffers.ArrayCapacity.Length(valueCount), group.Path == "weights" ? "SCALAR" : components == 4 ? "VEC4" : "VEC3");
        foreach (var item in curves) bindings[item.Binding] = bindings[item.Binding] with { Playable = true };
        return new(group.Node, group.Path, timeData, valueData, interpolation);
    }

    private static void WriteTransform(Stream output,
        List<(AnimationCurveData Curve, int Axis, string Property, int Binding, bool Euler)> curves,
        float[] times, Group group, bool cubic, CancellationToken ct)
    {
        var t = group.Node.Transform;
        var fallback = group.Path switch
        {
            "translation" => t is null ? Vector4.Zero : new(t.Position.X, t.Position.Y, t.Position.Z, 0),
            "scale" => t is null ? Vector4.One : new(t.Scale.X, t.Scale.Y, t.Scale.Z, 0),
            _ => t is null ? new(0, 0, 0, 1) : new(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W),
        };
        var isEuler = curves[0].Euler;
        if (isEuler) fallback = ToEuler(fallback);
        var previous = new Vector4(0, 0, 0, 1);
        var keyCursors = new int[curves.Count];
        Span<byte> data = stackalloc byte[16];
        foreach (var time in times)
        {
            ct.ThrowIfCancellationRequested();
            var value = fallback; var input = Vector4.Zero; var outSlope = Vector4.Zero;
            for (var curveIndex = 0; curveIndex < curves.Count; curveIndex++)
            {
                var item = curves[curveIndex];
                var sampled = AnimationCurveSampler.Evaluate(item.Curve, time);
                if (item.Axis < 0) value = sampled; else value[item.Axis] = sampled.X;
                if (cubic)
                {
                    // Timeline includes exactly authored keys plus constant holds at the ends.
                    var k = keyCursors[curveIndex];
                    while (k + 1 < item.Curve.Keys.Count && item.Curve.Keys[k + 1].Time <= time) k++;
                    keyCursors[curveIndex] = k;
                    if (item.Curve.Keys[k].Time == time)
                    { input = item.Curve.Keys[k].InSlope; outSlope = item.Curve.Keys[k].OutSlope; }
                    if (time == item.Curve.Keys[0].Time && time > 0) input = default;
                    if (time == item.Curve.Keys[^1].Time && time < times[^1]) outSlope = default;
                }
            }
            if (group.Path == "rotation")
            {
                if (isEuler) value = Euler(value);
                var length = Math.Sqrt((double)value.X * value.X + (double)value.Y * value.Y + (double)value.Z * value.Z + (double)value.W * value.W);
                if (!(length > 0) || !double.IsFinite(length)) throw new InvalidDataException("Animated quaternion is zero or nonfinite.");
                value = new((float)(value.X / length), (float)(value.Y / length),
                    (float)(value.Z / length), (float)(value.W / length));
                if (cubic)
                { input = NormalizeSlope(value, input, length); outSlope = NormalizeSlope(value, outSlope, length); }
                value.Y = -value.Y; value.Z = -value.Z; input.Y = -input.Y; input.Z = -input.Z;
                outSlope.Y = -outSlope.Y; outSlope.Z = -outSlope.Z;
                if (Vector4.Dot(previous, value) < 0) { value = -value; input = -input; outSlope = -outSlope; }
                previous = value;
            }
            else if (group.Path == "translation") { value.X = -value.X; input.X = -input.X; outSlope.X = -outSlope.X; }
            var dimension = group.Path == "rotation" ? 4 : 3;
            if (cubic) WriteVector(output, data, input, dimension);
            WriteVector(output, data, value, dimension);
            if (cubic) WriteVector(output, data, outSlope, dimension);
        }
    }

    private static void WriteMorph(Stream output,
        List<(AnimationCurveData Curve, int Axis, string Property, int Binding, bool Euler)> curves,
        float[] times, PreparedGltfGeometry geometry, GltfScene model, HierarchyNode node, CancellationToken ct)
    {
        var original = model.NodeWeights.GetValueOrDefault(node) ?? new float[geometry.Targets.Count];
        var values = new float[original.Length];
        Span<byte> buffer = stackalloc byte[4];
        foreach (var time in times)
        {
            ct.ThrowIfCancellationRequested(); original.CopyTo(values, 0);
            foreach (var item in curves)
                foreach (var channel in geometry.MorphChannels)
                    if (item.Property == "blendShape." + channel.Name)
                        GltfSceneBuilder.SetMorphWeights(values, channel, AnimationCurveSampler.Evaluate(item.Curve, time).X);
            foreach (var value in values)
            { if (!float.IsFinite(value)) throw new InvalidDataException("Animated morph weight is nonfinite."); BinaryPrimitives.WriteSingleLittleEndian(buffer, value); output.Write(buffer); }
        }
    }
    private static bool FiniteSlopes(AnimationCurveKey k)
        => Finite(k.InSlope) && Finite(k.OutSlope);
    private static bool Finite(Vector4 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);
    private static void WriteVector(Stream output, Span<byte> data, Vector4 value, int dimension)
    {
        if (!Finite(value)) throw new InvalidDataException("Animation output contains nonfinite values.");
        for (var axis = 0; axis < dimension; axis++) BinaryPrimitives.WriteSingleLittleEndian(data[(axis * 4)..], value[axis] == 0 ? 0 : value[axis]);
        output.Write(data[..(dimension * 4)]);
    }
    private static Vector4 Euler(Vector4 angles)
    {
        var radians = MathF.PI / 180;
        var x = Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.X * radians);
        var y = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.Y * radians);
        var z = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angles.Z * radians);
        var q = Quaternion.Multiply(y, Quaternion.Multiply(x, z));
        return new(q.X, q.Y, q.Z, q.W);
    }
    private static Vector4 ToEuler(Vector4 value)
    {
        var q = Quaternion.Normalize(new(value.X, value.Y, value.Z, value.W));
        var m = Matrix4x4.CreateFromQuaternion(q);
        var x = MathF.Asin(Math.Clamp(-m.M32, -1, 1));
        var y = MathF.Atan2(m.M31, m.M33); var z = MathF.Atan2(m.M12, m.M22);
        return new(x * 180 / MathF.PI, y * 180 / MathF.PI, z * 180 / MathF.PI, 0);
    }
    private static Vector4 NormalizeSlope(Vector4 unit, Vector4 slope, double length)
    {
        var dot = (double)unit.X * slope.X + (double)unit.Y * slope.Y + (double)unit.Z * slope.Z + (double)unit.W * slope.W;
        return new((float)((slope.X - unit.X * dot) / length), (float)((slope.Y - unit.Y * dot) / length),
            (float)((slope.Z - unit.Z * dot) / length), (float)((slope.W - unit.W * dot) / length));
    }
    private sealed class Group(HierarchyNode node, string path)
    {
        public HierarchyNode Node { get; } = node;
        public string Path { get; } = path;
        public List<(PreparedAnimationCurve Curve, int Axis, string Property, int Binding, bool Euler)> Curves { get; } = [];
    }
}
