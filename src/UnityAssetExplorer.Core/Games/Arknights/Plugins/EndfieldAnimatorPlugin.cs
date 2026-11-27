using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Games.Arknights.Plugins;

/// <summary>Owns the non-standard Endfield Animator layout; Core's reader stays layout-agnostic.</summary>
internal sealed class EndfieldAnimatorPlugin : IAssetTypePlugin
{
    private static readonly AssetHints Layout = new(new Dictionary<string, bool>
    {
        [AnimatorLayoutHints.HasOpaqueTail] = true,
        [AnimatorLayoutHints.HasAuxiliaryPointers] = true,
        [AnimatorLayoutHints.HasLodActivityFields] = true,
    });

    public string Name => "arknights.endfield.animator";
    public int Priority => 100;

    /// <summary>Only Animator objects; lets this plugin share priority 100 with the AnimationClip plugin.</summary>
    public IReadOnlyCollection<int> ClassIds { get; } = [(int)ClassId.Animator];

    public bool CanRead(AssetReadContext context)
    {
        var entry = context.Entry;
        if (entry.ClassId != (int)ClassId.Animator) return false;
        return !entry.HasTypeTree || entry.HasTypeField("m_StateOverride") ||
            entry.HasTypeField("m_LodBoneMask");
    }

    public object Read(AssetReadContext context)
    {
        var animator = AnimatorView.ReadStandard(context.Entry, Layout, context.CancellationToken);
        animator.Extensions["m_StateOverride"] = animator.StateOverride;
        animator.Extensions["m_LodBoneMask"] = animator.LodBoneMask;
        animator.Extensions["m_MorphAvatar"] = animator.MorphAvatar;
        animator.Extensions["m_EnableLOD"] = animator.EnableLod;
        animator.Extensions["m_CurrentLODLevel"] = animator.CurrentLodLevel;
        animator.Extensions["m_abilityLevel"] = animator.AbilityLevel;
        return animator;
    }
}
