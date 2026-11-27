using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MeshFilter;

/// <summary>
/// A <c>MeshFilter</c> component: its owning GameObject and the mesh it references. The body is a
/// plain <c>Component</c> (<c>m_GameObject</c>) followed by <c>m_Mesh</c>; there are no version
/// branches after the editor-only prefix.
/// </summary>
public sealed class MeshFilterView
{
    internal MeshFilterView(PPtr gameObject, PPtr mesh)
    {
        GameObject = gameObject;
        Mesh = mesh;
    }

    public PPtr GameObject { get; }

    public PPtr Mesh { get; }

    public static MeshFilterView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static MeshFilterView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.MeshFilter)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a MeshFilter.");
        }

        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        return ReadObject(
            entry.Open(),
            entry.File.Index.Header.Version,
            order,
            entry.File.TargetPlatform,
            cancellationToken);
    }

    /// <summary>Test seam: parses an object payload without a full SerializedFile.</summary>
    internal static MeshFilterView ReadObject(
        IRandomAccessSource source,
        uint fileVersion,
        ByteOrder order,
        int targetPlatform = 19,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);

        var gameObject = PPtr.Read(ref cursor, fileVersion);
        var mesh = PPtr.Read(ref cursor, fileVersion);
        if (cursor.Position != cursor.Length)
        {
            throw new InvalidDataException(
                $"MeshFilter layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                "the object does not match the known MeshFilter layout.");
        }

        return new MeshFilterView(gameObject, mesh);
    }
}
