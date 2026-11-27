// Standard field order: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>
/// A <c>GameObject</c> body: its component table, layer, name and active flag. GameObjects do not
/// start with <c>m_Name</c>; the component table comes first.
/// </summary>
public sealed class GameObjectView
{
    private GameObjectView(string name, int layer, ushort tag, bool isActive, IReadOnlyList<PPtr> components)
    {
        Name = name;
        Layer = layer;
        Tag = tag;
        IsActive = isActive;
        Components = components;
    }

    public string Name { get; }

    public int Layer { get; }

    public ushort Tag { get; }

    public bool IsActive { get; }

    public IReadOnlyList<PPtr> Components { get; }

    /// <summary>Reads only the name for a browser row, without allocating the component table.</summary>
    public static string ReadName(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        if (entry.ClassId != (int)ClassId.GameObject) throw new InvalidDataException("Name source is not a GameObject.");
        using var source = entry.Open();
        var file = entry.File.Index.Header;
        var cursor = new SourceCursor(source, 0, source.Length,
            file.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(128, source.Length), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, file.Version, entry.File.TargetPlatform);
        var version = UnityVersion.Parse(entry.File.UnityVersion);
        var stride = PptrSize(file.Version) + (version.AtLeast(5, 5) ? 0 : 4);
        var count = cursor.ReadCount(stride, trailingBytes: 11);
        cursor.Skip(checked((long)count * stride));
        cursor.Skip(4);
        return cursor.ReadAlignedString();
    }

    public static GameObjectView Read(
        AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.File.HasTypePlugins
            ? AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken)
            : ReadStandard(entry, cancellationToken);
    }

    public static GameObjectView ReadStandard(
        AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.GameObject)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a GameObject.");
        }

        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        return ReadObject(
            entry.Open(),
            UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version,
            order,
            entry.File.TargetPlatform,
            HasAlignedActiveFlag(entry),
            cancellationToken);
    }

    /// <summary>Test seam: parses an object payload without a full SerializedFile.</summary>
    internal static GameObjectView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        ByteOrder order,
        int targetPlatform = 19,
        bool alignActive = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);
        var count = cursor.ReadInt32();
        if (count < 0)
        {
            throw new InvalidDataException($"Negative GameObject component count {count}.");
        }

        var elementSize = PptrSize(fileVersion) + (version.AtLeast(5, 5) ? 0 : 4);
        // Reserve layer, the shortest aligned name, tag and active before allocating the table.
        if (cursor.Remaining < 11 || count > (cursor.Remaining - 11) / elementSize)
        {
            throw new InvalidDataException(
                $"GameObject component count {count} exceeds the remaining payload at 0x{cursor.Position:X}.");
        }

        var components = count == 0 ? [] : new PPtr[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!version.AtLeast(5, 5))
            {
                cursor.Skip(4); // class id precedes the PPtr in older builds
            }

            components[i] = PPtr.Read(ref cursor, fileVersion);
        }

        var layer = cursor.ReadInt32();
        var name = cursor.ReadAlignedString();
        var tag = cursor.ReadUInt16();
        var isActive = cursor.ReadBoolean();
        if (alignActive)
        {
            cursor.Align(4);
        }

        if (cursor.Position != cursor.Length)
        {
            throw new InvalidDataException(
                $"GameObject layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                "the object does not match the known GameObject layout.");
        }

        return new GameObjectView(name, layer, tag, isActive, components);
    }

    private static bool HasAlignedActiveFlag(AssetEntry entry)
    {
        var types = entry.File.Index.Types;
        if ((uint)entry.Info.TypeId < (uint)types.Count && types[entry.Info.TypeId].Type is { } tree)
        {
            foreach (var node in tree.Nodes)
            {
                if (node.Level == 1 && node.Name == "m_IsActive")
                {
                    return (node.MetaFlag & 0x4000) != 0;
                }
            }
        }

        return false;
    }

    private static int PptrSize(uint fileVersion) => fileVersion >= 14 ? 12 : 8;
}
