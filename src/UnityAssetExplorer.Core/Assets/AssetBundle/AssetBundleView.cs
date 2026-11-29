using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.AssetBundle;

/// <summary>Physical AssetBundle fields selected by an explicit plugin hint.</summary>
public static class AssetBundleLayoutHints
{
    /// <summary>Whether the file has <c>m_PathFlags</c> when no TypeTree is available.</summary>
    public const string HasPathFlags = "assetBundle.hasPathFlags";

    /// <summary>
    /// Forces the early <c>m_PathFlags</c> probe off when the TypeTree lists the field somewhere
    /// else. Arknights serializes <c>m_PathFlags</c> after <c>m_ExplicitDataLayout</c>, not directly
    /// after <c>m_Name</c>, so the preload table must be read without the four-byte skip.
    /// </summary>
    public const string NoPathFlagsAfterName = "assetBundle.noPathFlagsAfterName";
}

/// <summary>One entry of an AssetBundle's <c>m_Container</c>.</summary>
public readonly record struct AssetBundleEntry(string Path, int PreloadIndex, int PreloadSize, PPtr Asset);

/// <summary>
/// The readable part of an AssetBundle object. Only <c>m_Container</c> is kept: it maps the
/// project-relative asset path (for example <c>assets/ui/panel.prefab</c>) to the serialized
/// object, which is what <c>ExportLayout.ByContainerPath</c> needs.
/// </summary>
public sealed class AssetBundleView
{
    private AssetBundleView(string name, IReadOnlyList<AssetBundleEntry> container)
    {
        Name = name;
        Container = container;
    }

    public string Name { get; }

    public IReadOnlyList<AssetBundleEntry> Container { get; }
    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();

    public static AssetBundleView Read(AssetEntry entry)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry));

    public static AssetBundleView ReadStandard(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ClassId != (int)ClassId.AssetBundle)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not an AssetBundle.");
        }

        var source = entry.Open();
        var order = entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian;
        var cursor = new SourceCursor(source, 0, source.Length, order);
        var version = entry.File.Index.Header.Version;

        if (entry.File.TargetPlatform == -2)
        {
            cursor.Skip(4); // m_ObjectHideFlags
        }

        var name = cursor.ReadAlignedString();

        var hasPathFlags = !entry.Hints.GetBool(AssetBundleLayoutHints.NoPathFlagsAfterName) &&
            (entry.HasTypeTree
                ? entry.HasTypeField("m_PathFlags")
                : entry.Hints.GetBool(AssetBundleLayoutHints.HasPathFlags));
        if (hasPathFlags)
        {
            cursor.Skip(4); // m_PathFlags
        }

        var preloadCount = cursor.ReadInt32();
        if (preloadCount < 0)
        {
            throw new InvalidDataException($"AssetBundle '{name}' preload count {preloadCount} is invalid.");
        }

        var pptrSize = 4 + (version < 14 ? 4 : 8);
        cursor.Skip((long)preloadCount * pptrSize);

        var containerCount = cursor.ReadInt32();
        if (containerCount < 0)
        {
            throw new InvalidDataException($"AssetBundle '{name}' container count {containerCount} is invalid.");
        }

        cursor.ValidateCount(containerCount, 12 + pptrSize);
        var container = new AssetBundleEntry[ArrayCapacity.Length(containerCount)];
        for (var i = 0; i < containerCount; i++)
        {
            var path = cursor.ReadAlignedString();
            var preloadIndex = cursor.ReadInt32();
            var preloadSize = cursor.ReadInt32();
            var asset = PPtr.Read(ref cursor, version);
            container[i] = new AssetBundleEntry(path, preloadIndex, preloadSize, asset);
        }

        return new AssetBundleView(name, container);
    }
}
