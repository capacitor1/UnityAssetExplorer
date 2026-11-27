using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Games.Hsr.Plugins;

/// <summary>Owns the HSR Animator layout; the stock fields and private motion mode stay typed.</summary>
internal sealed class HsrAnimatorPlugin : IAssetTypePlugin
{
    private static readonly AssetHints Layout = new(new Dictionary<string, bool>
    {
        [AnimatorLayoutHints.HasMotionSkeletonMode] = true,
        // Local HSR Animators carry 16 unparsed bytes after the stock fields. They are
        // preserved as an explicitly declared opaque tail instead of being silently dropped.
        [AnimatorLayoutHints.HasOpaqueTail] = true,
    });

    public string Name => "hoyo.hsr.animator";
    public int Priority => 100;

    /// <summary>Only Animator objects; lets this plugin share priority 100 with the AnimationClip plugin.</summary>
    public IReadOnlyCollection<int> ClassIds { get; } = [(int)ClassId.Animator];

    public bool CanRead(AssetReadContext context)
    {
        var entry = context.Entry;
        if (entry.ClassId != (int)ClassId.Animator) return false;
        return !entry.HasTypeTree || entry.HasTypeField("m_MotionSkeletonMode");
    }

    public object Read(AssetReadContext context)
    {
        var animator = AnimatorView.ReadStandard(context.Entry, Layout, context.CancellationToken);
        animator.Extensions["m_MotionSkeletonMode"] = animator.MotionSkeletonMode;
        if (animator.OpaqueTail is { } tail) animator.Extensions["m_AnimatorTail"] = tail;
        return animator;
    }
}
