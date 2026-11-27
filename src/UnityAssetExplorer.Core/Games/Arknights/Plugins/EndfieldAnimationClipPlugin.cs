using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;

namespace UnityAssetExplorer.Core.Games.Arknights.Plugins;

/// <summary>
/// Owns the Endfield AnimationClip layout. Core only sees the standard AnimationClipData plus
/// the plugin-owned extension bag; the ACL fields never enter Core's public asset model.
/// </summary>
internal sealed class EndfieldAnimationClipPlugin : IAssetTypePlugin
{
    private static readonly AssetHints Layout = new(new Dictionary<string, bool>
    {
        [AnimationClipLayoutHints.HasTransferCompressed] = true,
        [AnimationClipLayoutHints.HasAlternateDenseBuffer] = true,
        [AnimationClipLayoutHints.HasAlternateTypeAfterWrapMode] = true,
        [AnimationClipLayoutHints.HasAuxiliaryCompressedBuffer] = true,
        [AnimationClipLayoutHints.HasClipTransitionTail] = true,
        [AnimationClipLayoutHints.HasEventHashCodeType] = true,
        [AnimationClipLayoutHints.HasAclCompressedBuffer] = true,
    });

    public string Name => "arknights.endfield.animation-clip";
    public int Priority => 100;

    /// <summary>Only AnimationClip objects; lets this plugin share priority 100 with the Animator plugin.</summary>
    public IReadOnlyCollection<int> ClassIds { get; } = [(int)ClassId.AnimationClip];

    public bool CanRead(AssetReadContext context)
    {
        var entry = context.Entry;
        if (entry.ClassId != (int)ClassId.AnimationClip) return false;
        // Without a TypeTree the selected plugin is the only layout information available.
        return !entry.HasTypeTree || entry.HasTypeField("m_TransferCompressed") ||
            entry.HasTypeField("m_ACLType") || entry.HasTypeField("m_AclCompressedBuffer");
    }

    public object Read(AssetReadContext context)
    {
        var clip = AnimationClipView.ReadStandard(context.Entry, Layout, context.CancellationToken);
        if (clip.Muscle is { } muscle)
        {
            // The private names live only here. Another Endfield type can read them by string.
            clip.Extensions["m_ACLType"] = muscle.AlternateDenseType;
            clip.Extensions["m_ACLByteCount"] = muscle.AlternateDenseEncodedBytes;
            clip.Extensions["m_ACLDecoded"] = muscle.AlternateDenseDecoded;
            if (muscle.AlternateDenseData is { } data) clip.Extensions["m_ACLData"] = data;
        }
        return clip;
    }
}
