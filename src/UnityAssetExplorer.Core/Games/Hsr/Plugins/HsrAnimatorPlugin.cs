using UnityAssetExplorer.Core.Assets.Animation.Animator;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Games.Hsr.Plugins;

/// <summary>Owns the HSR-family Animator layout; the stock fields and private motion mode stay typed.</summary>
internal sealed class HsrAnimatorPlugin : IAssetTypePlugin
{
    private readonly AssetHints _layout;
    private readonly string _name;

    /// <summary>Live HSR: the motion mode is followed by 16 unparsed bytes in every local sample.</summary>
    public HsrAnimatorPlugin()
        : this("hoyo.hsr.animator", hasOpaqueTail: true)
    {
    }

    /// <summary>CBT2 shares the motion mode but has no declared opaque tail after the stock fields.</summary>
    public HsrAnimatorPlugin(string name, bool hasOpaqueTail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
        _layout = new AssetHints(new Dictionary<string, bool>
        {
            [AnimatorLayoutHints.HasMotionSkeletonMode] = true,
            [AnimatorLayoutHints.HasOpaqueTail] = hasOpaqueTail,
        });
    }

    public string Name => _name;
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
        var animator = AnimatorView.ReadStandard(context.Entry, _layout, context.CancellationToken);
        animator.Extensions["m_MotionSkeletonMode"] = animator.MotionSkeletonMode;
        if (animator.OpaqueTail is { } tail) animator.Extensions["m_AnimatorTail"] = tail;
        return animator;
    }
}
