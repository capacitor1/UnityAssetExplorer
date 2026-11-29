// Unity ANIM shape: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using System.Globalization;
using System.Numerics;
using System.Text;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Mesh;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Streams genuine Unity tagged ANIM YAML, not JSON or a whole-document StringBuilder.</summary>
public static class AnimationClipYamlWriter
{
    public static void Write(string path, DecodedAnimationClip clip, AnimationBindingNames? names = null,
        AssetFile? owner = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false), 1 << 16);
        Write(writer, clip, names, owner, cancellationToken);
    }

    public static void Write(TextWriter writer, DecodedAnimationClip clip, AnimationBindingNames? names = null,
        AssetFile? owner = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(clip);
        cancellationToken.ThrowIfCancellationRequested();
        if (clip.Source.HasEncodedAnimation && !clip.EncodedCurvesDecoded)
            throw clip.Source.QuantizedClip is not null
                ? QuantizedClipData.DecoderUnavailable()
                : AclAnimationData.DecoderUnavailable();
        names ??= new();
        var source = clip.Source;
        var packedPaths = new HashSet<string>(source.CompressedRotations.Count, StringComparer.Ordinal);
        foreach (var packed in source.CompressedRotations) packedPaths.Add(packed.Path);
        writer.Write("%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!74 &7400000\nAnimationClip:\n");
        writer.Write("  m_ObjectHideFlags: 0\n  m_CorrespondingSourceObject: {fileID: 0}\n  m_PrefabInstance: {fileID: 0}\n  m_PrefabAsset: {fileID: 0}\n  m_Name: ");
        Quote(writer, source.Name, cancellationToken);
        writer.Write("\n  serializedVersion: 6\n  m_Legacy: "); writer.Write(source.Legacy ? '1' : '0');
        writer.Write("\n  m_Compressed: "); writer.Write(source.CompressedRotations.Count > 0 ? '1' : '0');
        writer.Write("\n  m_UseHighQualityCurve: "); writer.Write(source.UseHighQualityCurve ? '1' : '0'); writer.Write('\n');
        WriteCurves(writer, "m_RotationCurves", clip, AnimationCurveKind.Rotation, names, owner, packedPaths, cancellationToken);
        WritePacked(writer, source.CompressedRotations, cancellationToken);
        WriteCurves(writer, "m_EulerCurves", clip, AnimationCurveKind.Euler, names, owner, packedPaths, cancellationToken);
        WriteCurves(writer, "m_PositionCurves", clip, AnimationCurveKind.Position, names, owner, packedPaths, cancellationToken);
        WriteCurves(writer, "m_ScaleCurves", clip, AnimationCurveKind.Scale, names, owner, packedPaths, cancellationToken);
        WriteCurves(writer, "m_FloatCurves", clip, AnimationCurveKind.Float, names, owner, packedPaths, cancellationToken);
        WritePPtrCurves(writer, clip.PPtrCurves, names, owner, cancellationToken);
        Number(writer, "  m_SampleRate: ", source.SampleRate);
        writer.Write("  m_WrapMode: "); writer.Write(source.WrapMode.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
        writer.Write("  m_Bounds:\n    m_Center: "); Vector(writer, new(source.BoundsCenter, 0), 3); writer.Write('\n');
        writer.Write("    m_Extent: "); Vector(writer, new(source.BoundsExtent, 0), 3); writer.Write('\n');
        WriteBindings(writer, source, owner, cancellationToken);
        WriteSettings(writer, source.Settings);
        writer.Write("  m_EditorCurves: []\n  m_EulerEditorCurves: []\n  m_HasGenericRootTransform: ");
        writer.Write(source.HasGenericRootTransform ? '1' : '0');
        writer.Write("\n  m_HasMotionFloatCurves: "); writer.Write(source.HasMotionFloatCurves ? '1' : '0'); writer.Write('\n');
        if (source.Events.Count == 0) writer.Write("  m_Events: []\n");
        else
        {
            writer.Write("  m_Events:\n");
            foreach (var item in source.Events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Number(writer, "  - time: ", item.Time);
                writer.Write("    functionName: "); Quote(writer, item.FunctionName, cancellationToken); writer.Write('\n');
                writer.Write("    data: "); Quote(writer, item.Data, cancellationToken); writer.Write('\n');
                writer.Write("    objectReferenceParameter: "); Pointer(writer, item.ObjectReference, owner); writer.Write('\n');
                Number(writer, "    floatParameter: ", item.FloatParameter);
                writer.Write("    intParameter: "); writer.Write(item.IntParameter.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
                writer.Write("    messageOptions: "); writer.Write(item.MessageOptions.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            }
        }
        AnimationClipOpaqueYamlWriter.Write(writer, source, cancellationToken);
    }

    private static void WriteCurves(TextWriter writer, string label, DecodedAnimationClip clip,
        AnimationCurveKind kind, AnimationBindingNames names, AssetFile? owner, HashSet<string> packedPaths,
        CancellationToken ct)
    {
        var any = false;
        foreach (var curve in clip.Curves)
        {
            if (curve.Kind != kind) continue;
            // A compressed curve is preserved in its original packed slot, not emitted twice.
            if (kind == AnimationCurveKind.Rotation && curve.LinearSamples &&
                curve.Path is { } curvePath && packedPaths.Contains(curvePath)) continue;
            ct.ThrowIfCancellationRequested();
            if (!any) { writer.Write("  "); writer.Write(label); writer.Write(":\n"); any = true; }
            writer.Write("  - curve:\n      serializedVersion: 2\n      m_Curve:");
            writer.Write(curve.Keys.Count == 0 ? " []\n" : "\n");
            for (var keyIndex = 0; keyIndex < curve.Keys.Count; keyIndex++)
            {
                var key = curve.Keys[keyIndex];
                var input = key.InSlope; var output = key.OutSlope;
                if (curve.LinearSamples)
                {
                    input = keyIndex == 0 ? default : LinearSlope(curve, keyIndex - 1, keyIndex);
                    output = keyIndex == curve.Keys.Count - 1 ? default : LinearSlope(curve, keyIndex, keyIndex + 1);
                }
                ct.ThrowIfCancellationRequested();
                writer.Write("      - serializedVersion: 3\n"); Number(writer, "        time: ", key.Time);
                writer.Write("        value: "); Vector(writer, key.Value, curve.Dimension); writer.Write('\n');
                writer.Write("        inSlope: "); Vector(writer, input, curve.Dimension); writer.Write('\n');
                writer.Write("        outSlope: "); Vector(writer, output, curve.Dimension); writer.Write('\n');
                writer.Write("        tangentMode: 0\n        weightedMode: "); writer.Write(key.WeightedMode.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
                writer.Write("        inWeight: "); Vector(writer, key.InWeight, curve.Dimension); writer.Write('\n');
                writer.Write("        outWeight: "); Vector(writer, key.OutWeight, curve.Dimension); writer.Write('\n');
            }
            writer.Write("      m_PreInfinity: "); writer.Write(curve.PreInfinity.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            writer.Write("      m_PostInfinity: "); writer.Write(curve.PostInfinity.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            writer.Write("      m_RotationOrder: "); writer.Write(curve.RotationOrder.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            if (kind == AnimationCurveKind.Float)
            { writer.Write("    attribute: "); Quote(writer, names.Property(curve), ct); writer.Write('\n'); }
            writer.Write("    path: "); Quote(writer, names.Path(curve), ct); writer.Write('\n');
            if (kind == AnimationCurveKind.Float)
            {
                writer.Write("    classID: "); writer.Write(curve.ClassId.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
                writer.Write("    script: "); Pointer(writer, curve.Script, owner); writer.Write('\n');
                writer.Write("    flags: "); writer.Write(curve.Flags.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            }
        }
        if (!any) { writer.Write("  "); writer.Write(label); writer.Write(": []\n"); }
    }

    private static Vector4 LinearSlope(AnimationCurveData curve, int from, int to)
    {
        var left = curve.Keys[from];
        var right = curve.Keys[to];
        var span = right.Time - left.Time;
        // Keys produced by an unpacked cache are not re-validated while loading; a non-increasing
        // pair would otherwise write .inf/.nan into the ANIM instead of reporting corrupt data.
        if (!(span > 0))
            throw new InvalidDataException("Linear animation keys are not strictly increasing.");
        return (right.Value - left.Value) / span;
    }

    private static void WritePPtrCurves(TextWriter writer, IReadOnlyList<AnimationPPtrCurve> curves,
        AnimationBindingNames names, AssetFile? owner, CancellationToken ct)
    {
        writer.Write(curves.Count == 0 ? "  m_PPtrCurves: []\n" : "  m_PPtrCurves:\n");
        foreach (var curve in curves)
        {
            writer.Write("  - curve:"); writer.Write(curve.Keys.Count == 0 ? " []\n" : "\n");
            foreach (var key in curve.Keys)
            {
                ct.ThrowIfCancellationRequested(); Number(writer, "    - time: ", key.Time);
                writer.Write("      value: "); Pointer(writer, key.Value, owner); writer.Write('\n');
            }
            writer.Write("    attribute: "); Quote(writer, curve.Property ?? "pptr_" + curve.Attribute.ToString(CultureInfo.InvariantCulture), ct); writer.Write('\n');
            writer.Write("    path: "); Quote(writer, names.Path(curve.Path, curve.PathHash), ct); writer.Write('\n');
            writer.Write("    classID: "); writer.Write(curve.ClassId.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            writer.Write("    script: "); Pointer(writer, curve.Script, owner); writer.Write('\n');
            writer.Write("    flags: "); writer.Write(curve.Flags.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
        }
    }

    private static void WriteBindings(TextWriter writer, AnimationClipData clip, AssetFile? owner, CancellationToken ct)
    {
        writer.Write("  m_ClipBindingConstant:\n");
        writer.Write(clip.Bindings.Count == 0 ? "    genericBindings: []\n" : "    genericBindings:\n");
        foreach (var binding in clip.Bindings)
        {
            ct.ThrowIfCancellationRequested();
            writer.Write("    - serializedVersion: 2\n      path: "); writer.Write(binding.Path.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n      attribute: "); writer.Write(binding.Attribute.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n      script: "); Pointer(writer, binding.Script, owner);
            writer.Write("\n      classID: "); writer.Write(binding.TypeId.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n      customType: "); writer.Write(binding.CustomType.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n      isPPtrCurve: "); writer.Write(binding.IsPPtrCurve ? '1' : '0');
            writer.Write("\n      isIntCurve: "); writer.Write(binding.IsIntCurve ? '1' : '0'); writer.Write('\n');
            if (binding.SerializeReferenceCurve is { } reference)
            {
                writer.Write("      isSerializeReferenceCurve: "); writer.Write(reference.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            }
            if (binding.MetaData is { } metadata)
            {
                writer.Write("      metaData: "); writer.Write(metadata.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
            }
        }
        writer.Write(clip.PPtrCurveMapping.Count == 0 ? "    pptrCurveMapping: []\n" : "    pptrCurveMapping:\n");
        foreach (var pointer in clip.PPtrCurveMapping) { writer.Write("    - "); Pointer(writer, pointer, owner); writer.Write('\n'); }
    }

    private static void WriteSettings(TextWriter writer, AnimationClipSettings s)
    {
        writer.Write("  m_AnimationClipSettings:\n    serializedVersion: 2\n    m_AdditiveReferencePoseClip: {fileID: 0}\n    m_AdditiveReferencePoseTime: 0\n");
        Number(writer, "    m_StartTime: ", s.StartTime); Number(writer, "    m_StopTime: ", s.StopTime);
        Number(writer, "    m_OrientationOffsetY: ", s.OrientationOffsetY); Number(writer, "    m_Level: ", s.Level);
        Number(writer, "    m_CycleOffset: ", s.CycleOffset); writer.Write("    m_HasAdditiveReferencePose: 0\n");
        Flag(writer, "m_LoopTime", s.LoopTime); Flag(writer, "m_LoopBlend", s.LoopBlend);
        Flag(writer, "m_LoopBlendOrientation", s.LoopBlendOrientation); Flag(writer, "m_LoopBlendPositionY", s.LoopBlendPositionY);
        Flag(writer, "m_LoopBlendPositionXZ", s.LoopBlendPositionXZ); Flag(writer, "m_KeepOriginalOrientation", s.KeepOriginalOrientation);
        Flag(writer, "m_KeepOriginalPositionY", s.KeepOriginalPositionY); Flag(writer, "m_KeepOriginalPositionXZ", s.KeepOriginalPositionXZ);
        Flag(writer, "m_HeightFromFeet", s.HeightFromFeet); Flag(writer, "m_Mirror", s.Mirror);
    }
    private static void Flag(TextWriter writer, string label, bool value)
    { writer.Write("    "); writer.Write(label); writer.Write(": "); writer.Write(value ? '1' : '0'); writer.Write('\n'); }

    private static void WritePacked(TextWriter writer, IReadOnlyList<PackedRotationCurve> packed, CancellationToken ct)
    {
        writer.Write(packed.Count == 0 ? "  m_CompressedRotationCurves: []\n" : "  m_CompressedRotationCurves:\n");
        foreach (var curve in packed)
        {
            writer.Write("  - m_Path: "); Quote(writer, curve.Path, ct); writer.Write('\n');
            writer.Write("    m_Times:\n      m_NumItems: "); writer.Write(curve.Times.NumItems.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n      m_Data: "); Hex(writer, curve.Times.Data, ct);
            writer.Write("\n      m_BitSize: "); writer.Write(curve.Times.BitSize.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n    m_Values:\n      m_NumItems: "); writer.Write(curve.ValueCount.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n      m_Data: "); Hex(writer, curve.Values, ct);
            writer.Write("\n    m_Slopes:\n      m_NumItems: "); writer.Write(curve.Slopes.NumItems.ToString(CultureInfo.InvariantCulture));
            writer.Write('\n'); Number(writer, "      m_Range: ", curve.Slopes.Range); Number(writer, "      m_Start: ", curve.Slopes.Start);
            writer.Write("      m_Data: "); Hex(writer, curve.Slopes.Data, ct);
            writer.Write("\n      m_BitSize: "); writer.Write(curve.Slopes.BitSize.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n    m_PreInfinity: "); writer.Write(curve.PreInfinity.ToString(CultureInfo.InvariantCulture));
            writer.Write("\n    m_PostInfinity: "); writer.Write(curve.PostInfinity.ToString(CultureInfo.InvariantCulture)); writer.Write('\n');
        }
    }

    private static void Pointer(TextWriter writer, PPtr value, AssetFile? owner)
    {
        writer.Write("{fileID: "); writer.Write(value.PathId.ToString(CultureInfo.InvariantCulture));
        if (value.FileId != 0 && value.PathId != 0)
        {
            if (owner is null || value.FileId < 1 || value.FileId > owner.Index.Externals.Count)
                throw new InvalidDataException("ANIM external PPtr has no valid declaring file.");
            var external = owner.Index.Externals[value.FileId - 1];
            writer.Write(", guid: "); writer.Write(external.Guid.ToString("N")); writer.Write(", type: ");
            writer.Write(external.Type.ToString(CultureInfo.InvariantCulture));
        }
        writer.Write('}');
    }
    private static void Number(TextWriter writer, string prefix, float value)
    { writer.Write(prefix); Float(writer, value); writer.Write('\n'); }
    private static void Float(TextWriter writer, float value)
        => writer.Write(float.IsNaN(value) ? ".nan" : float.IsPositiveInfinity(value) ? ".inf" :
            float.IsNegativeInfinity(value) ? "-.inf" : value == 0 ? "0" : value.ToString("R", CultureInfo.InvariantCulture));
    private static void Vector(TextWriter writer, Vector4 value, int dimension)
    {
        if (dimension == 1) { Float(writer, value.X); return; }
        writer.Write('{');
        for (var axis = 0; axis < dimension; axis++)
        { if (axis > 0) writer.Write(", "); writer.Write("xyzw"[axis]); writer.Write(": "); Float(writer, value[axis]); }
        writer.Write('}');
    }
    private static void Hex(TextWriter writer, byte[] bytes, CancellationToken ct)
    {
        if (bytes.Length == 0) { writer.Write("''"); return; }
        Span<char> buffer = stackalloc char[512];
        for (var offset = 0; offset < bytes.Length;)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(bytes.Length - offset, buffer.Length / 2);
            for (var i = 0; i < count; i++)
            { var b = bytes[offset + i]; buffer[i * 2] = "0123456789abcdef"[b >> 4]; buffer[i * 2 + 1] = "0123456789abcdef"[b & 15]; }
            writer.Write(buffer[..(count * 2)]); offset += count;
        }
    }
    private static void Quote(TextWriter writer, string value, CancellationToken ct)
    {
        writer.Write('"');
        for (var i = 0; i < value.Length; i++)
        {
            if ((i & 4095) == 0) ct.ThrowIfCancellationRequested();
            var c = value[i];
            switch (c)
            {
                case '"': writer.Write("\\\""); break;
                case '\\': writer.Write("\\\\"); break;
                case '\n': writer.Write("\\n"); break;
                case '\r': writer.Write("\\r"); break;
                case '\t': writer.Write("\\t"); break;
                default:
                    if (char.IsControl(c)) { writer.Write("\\u"); writer.Write(((int)c).ToString("X4", CultureInfo.InvariantCulture)); }
                    else writer.Write(c);
                    break;
            }
        }
        writer.Write('"');
    }
}
