using System.Collections.Frozen;
using System.Globalization;
using UnityAssetExplorer.Core.Assets.Animation.Common;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimationClip;

/// <summary>Names are binding-context data; a shared clip is never changed to suit an Animator.</summary>
public sealed class AnimationBindingNames
{
    private static readonly FrozenDictionary<uint, string> KnownProperties = BuildProperties();
    public IReadOnlyDictionary<uint, string> Paths { get; init; } = new Dictionary<uint, string>();
    public Func<AnimationCurveData, string?>? PropertyResolver { get; init; }

    public string Path(AnimationCurveData curve) => Path(curve.Path, curve.PathHash);
    public string Path(string? path, uint hash)
        => path ?? (hash == 0 ? string.Empty : Paths.TryGetValue(hash, out var value) ? value :
            "path_" + hash.ToString(CultureInfo.InvariantCulture));

    public string Property(AnimationCurveData curve)
    {
        if (curve.Property is { } name) return name;
        if (curve.Kind != AnimationCurveKind.Float)
            return curve.Kind switch { AnimationCurveKind.Position => "m_LocalPosition", AnimationCurveKind.Rotation => "m_LocalRotation",
                AnimationCurveKind.Scale => "m_LocalScale", AnimationCurveKind.Euler => "localEulerAnglesRaw", _ => string.Empty };
        if (curve.CustomType == 8 && HumanoidCurveNames.Name(curve.Attribute, curve.Version) is { } muscle) return muscle;
        if (PropertyResolver?.Invoke(curve) is { } resolved) return resolved;
        if (KnownProperties.TryGetValue(curve.Attribute, out var known)) return known;
        if (curve.CustomType == 21) return $"m_Materials.Array.data[{curve.Attribute}]";
        if (curve.CustomType == 23 && curve.Attribute == 0) return "m_Sprite";
        return (curve.CustomType == 20 ? "blendShape." : curve.ClassId == 114 ? "script_" : "typetree_") +
            curve.Attribute.ToString(CultureInfo.InvariantCulture);
    }

    private static FrozenDictionary<uint, string> BuildProperties()
    {
        var names = new[] { "m_IsActive", "m_Enabled", "m_LocalPosition.x", "m_LocalPosition.y", "m_LocalPosition.z",
            "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w",
            "m_LocalScale.x", "m_LocalScale.y", "m_LocalScale.z", "m_AnchoredPosition.x", "m_AnchoredPosition.y",
            "m_AnchorMin.x", "m_AnchorMin.y", "m_AnchorMax.x", "m_AnchorMax.y", "m_SizeDelta.x", "m_SizeDelta.y",
            "m_Pivot.x", "m_Pivot.y", "m_Color.r", "m_Color.g", "m_Color.b", "m_Color.a",
            "m_Intensity", "m_Range", "m_SpotAngle", "m_ColorTemperature", "m_ReceiveShadows", "m_SortingOrder" };
        return names.ToFrozenDictionary(AnimationHash.Compute, static name => name);
    }
}
