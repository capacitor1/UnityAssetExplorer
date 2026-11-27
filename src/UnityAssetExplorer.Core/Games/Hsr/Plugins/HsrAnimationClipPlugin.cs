using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;
using System.Collections.Frozen;

namespace UnityAssetExplorer.Core.Games.Hsr.Plugins;

/// <summary>
/// Owns the HSR AnimationClip layout. Core receives the standard AnimationClipData; the
/// private dense encoded clip, binding tail, and range stay in the plugin-owned extension bag.
/// </summary>
internal sealed class HsrAnimationClipPlugin : IAssetTypePlugin
{
    // AnimeStudio/Classes/AnimationClip.cs ClipMuscleConstant.HasShortIndexArray.
    private static readonly FrozenSet<string> ShortIndexHashes = new[]
    {
        "AC7ACA4D7AF2D1C1A4498E0FC82DA456",
        "E708B1872AE48FD688AC012DF4A7A178",
        "055AA41C7639327940F8900103A10356",
        "82E1E738FBDE87C5A8DAE868F0578A4D",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly AssetHints BaseLayout = new(new Dictionary<string, bool>
    {
        [AnimationClipLayoutHints.HasDenseEncodedClip] = true,
        [AnimationClipLayoutHints.HasInlineEncodedClipTail] = true,
    }, new Dictionary<string, int>
    {
        // The reference leaves four trailing bytes unread after the event list. They are
        // constant in every local sample; preserve them as declared opaque bytes.
        [AnimationClipLayoutHints.InlineEncodedClipTailOpaqueTrailerSize] = 4,
    });

    public string Name => "hoyo.hsr.animation-clip";
    public int Priority => 100;

    /// <summary>Only AnimationClip objects; lets this plugin share priority 100 with the Animator plugin.</summary>
    public IReadOnlyCollection<int> ClassIds { get; } = [(int)ClassId.AnimationClip];

    public bool CanRead(AssetReadContext context)
    {
        var entry = context.Entry;
        if (entry.ClassId != (int)ClassId.AnimationClip) return false;
        return !entry.HasTypeTree || entry.HasTypeField("m_AclClipData") ||
            entry.HasTypeField("m_AclBindings") || entry.HasTypeField("m_ACLClip");
    }

    public object Read(AssetReadContext context)
    {
        var entry = context.Entry;
        var shortIndex = ResolveShortIndexArray(entry);
        AnimationClipData clip;
        if (shortIndex is { } known)
        {
            clip = AnimationClipView.ReadStandard(entry, Layout(known), context.CancellationToken);
        }
        else
        {
            // No TypeTree and no known hash. Try Int32 first, then Int16; a wrong width shifts
            // every following field, so the reader's exact-consumption check rejects it.
            try
            {
                clip = AnimationClipView.ReadStandard(entry, Layout(false), context.CancellationToken);
            }
            catch (InvalidDataException first)
            {
                try
                {
                    clip = AnimationClipView.ReadStandard(entry, Layout(true), context.CancellationToken);
                }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException(
                        $"HSR AnimationClip '{entry.Name}' did not match either index-array width.", first);
                }
            }
        }

        if (clip.Muscle?.Acl is { } dense)
        {
            clip.Extensions["m_ACLClip"] = dense;
            clip.Extensions["m_ACLCurveCount"] = dense.CurveCount;
            clip.Extensions["m_ACLConstCurveCount"] = dense.ScalarCurveCount;
        }
        if (clip.InlineEncodedTail is { } tail)
        {
            clip.Extensions["m_AclClipData"] = tail.Data;
            clip.Extensions["m_AclBindings"] = tail.Bindings;
            clip.Extensions["m_AclRange"] = (tail.RangeStart, tail.RangeEnd);
        }
        return clip;
    }

    private static AssetHints Layout(bool shortIndex)
        => BaseLayout.With(new Dictionary<string, bool>
        {
            [AnimationClipLayoutHints.HasShortIndexArray] = shortIndex,
        });

    private static bool? ResolveShortIndexArray(AssetEntry entry)
    {
        if (entry.HasTypeTree)
        {
            var type = entry.File.Index.Types[entry.Info.TypeId].Type;
            if (type is not null)
            {
                foreach (var node in type.Nodes)
                {
                    if (!string.Equals(node.Name, "m_IndexArray", StringComparison.Ordinal)) continue;
                    return node.Type is "SInt16" or "Int16" or "short";
                }
            }
            return null;
        }

        var hash = Convert.ToHexString(entry.File.Index.Types[entry.Info.TypeId].OldTypeHash ?? []);
        return ShortIndexHashes.Contains(hash) ? true : null;
    }
}
