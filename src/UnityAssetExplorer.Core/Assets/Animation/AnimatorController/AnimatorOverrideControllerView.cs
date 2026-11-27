// Standard layout: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Animation.AnimatorController;

public readonly record struct AnimationClipOverride(PPtr Original, PPtr Override);
public sealed record AnimatorOverrideControllerView(string Name, PPtr Controller, IReadOnlyList<AnimationClipOverride> Clips)
{
    public static AnimatorOverrideControllerView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static AnimatorOverrideControllerView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.ClassId != (int)ClassId.AnimatorOverrideController)
            throw new InvalidDataException("Object is not an AnimatorOverrideController.");
        var source = entry.Open();
        var version = entry.File.Index.Header.Version;
        var cursor = new SourceCursor(source, 0, source.Length,
            entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, version, entry.File.TargetPlatform);
        var name = cursor.ReadAlignedString();
        var controller = PPtr.Read(ref cursor, version);
        var count = cursor.ReadCount(version >= 14 ? 24 : 16);
        var clips = new AnimationClipOverride[ArrayCapacity.Length(count)];
        for (var i = 0; i < clips.Length; i++) clips[i] = new(PPtr.Read(ref cursor, version), PPtr.Read(ref cursor, version));
        if (cursor.Remaining != 0)
            throw new InvalidDataException($"AnimatorOverrideController layout consumed {cursor.Position} of {cursor.Length} bytes.");
        return new(name, controller, clips);
    }
}
