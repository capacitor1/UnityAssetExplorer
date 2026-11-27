// Standard field order: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.GameObject;

/// <summary>Local transform values and the parent/child links used to rebuild a hierarchy.</summary>
public sealed class TransformView
{
    internal TransformView(
        PPtr gameObject,
        (float X, float Y, float Z, float W) rotation,
        (float X, float Y, float Z) position,
        (float X, float Y, float Z) scale,
        IReadOnlyList<PPtr> children,
        PPtr father,
        RectTransformValues? rect)
    {
        GameObject = gameObject;
        Rotation = rotation;
        Position = position;
        Scale = scale;
        Children = children;
        Father = father;
        Rect = rect;
    }

    public PPtr GameObject { get; }

    public (float X, float Y, float Z, float W) Rotation { get; }

    public (float X, float Y, float Z) Position { get; }

    public (float X, float Y, float Z) Scale { get; }

    public IReadOnlyList<PPtr> Children { get; }

    public PPtr Father { get; }

    /// <summary>RectTransform-only fields; <see langword="null"/> for a plain Transform.</summary>
    public RectTransformValues? Rect { get; }

    public static TransformView Read(
        AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.File.HasTypePlugins
            ? AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken)
            : ReadStandard(entry, cancellationToken);
    }

    public static TransformView ReadStandard(
        AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var isRect = entry.ClassId == (int)ClassId.RectTransform;
        if (!isRect && entry.ClassId != (int)ClassId.Transform)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a Transform.");
        }

        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        return ReadObject(
            entry.Open(),
            UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version,
            order,
            isRect,
            entry.File.TargetPlatform,
            cancellationToken);
    }

    /// <summary>Test seam: parses an object payload without a full SerializedFile.</summary>
    internal static TransformView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        ByteOrder order,
        bool isRectTransform,
        int targetPlatform = 19,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);
        var gameObject = PPtr.Read(ref cursor, fileVersion);
        var rotation = ReadQuaternion(ref cursor);
        var position = ReadVector3(ref cursor);
        var scale = ReadVector3(ref cursor);

        var childCount = cursor.ReadInt32();
        if (childCount < 0)
        {
            throw new InvalidDataException($"Negative Transform child count {childCount}.");
        }

        var pptrSize = fileVersion >= 14 ? 12 : 8;
        var tailSize = pptrSize + (isRectTransform ? 40 : 0);
        if (cursor.Remaining < tailSize || childCount > (cursor.Remaining - tailSize) / pptrSize)
        {
            throw new InvalidDataException(
                $"Transform child count {childCount} exceeds the remaining payload at 0x{cursor.Position:X}.");
        }

        var children = childCount == 0 ? [] : new PPtr[ArrayCapacity.Length(childCount)];
        for (var i = 0; i < childCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            children[i] = PPtr.Read(ref cursor, fileVersion);
        }

        var father = PPtr.Read(ref cursor, fileVersion);
        RectTransformValues? rect = null;
        if (isRectTransform)
        {
            rect = new RectTransformValues(
                ReadVector2(ref cursor),
                ReadVector2(ref cursor),
                ReadVector2(ref cursor),
                ReadVector2(ref cursor),
                ReadVector2(ref cursor));
        }

        if (cursor.Position != cursor.Length)
        {
            throw new InvalidDataException(
                $"Transform layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                "the object does not match the known Transform layout.");
        }

        return new TransformView(gameObject, rotation, position, scale, children, father, rect);
    }

    internal void ValidateGltfTransform()
    {
        if (!IsFinite(Position) || !IsFinite(Scale) ||
            !float.IsFinite(Rotation.X) || !float.IsFinite(Rotation.Y) ||
            !float.IsFinite(Rotation.Z) || !float.IsFinite(Rotation.W))
        {
            throw new InvalidDataException("Transform contains non-finite local TRS values.");
        }

        if (Rotation.X == 0 && Rotation.Y == 0 && Rotation.Z == 0 && Rotation.W == 0)
        {
            throw new InvalidDataException("Transform has a zero-length local rotation quaternion.");
        }
    }

    private static bool IsFinite((float X, float Y, float Z) value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static (float X, float Y) ReadVector2(ref SourceCursor cursor)
    {
        var x = cursor.ReadSingle();
        var y = cursor.ReadSingle();
        return (x, y);
    }

    private static (float X, float Y, float Z) ReadVector3(ref SourceCursor cursor)
    {
        var x = cursor.ReadSingle();
        var y = cursor.ReadSingle();
        var z = cursor.ReadSingle();
        return (x, y, z);
    }

    private static (float X, float Y, float Z, float W) ReadQuaternion(ref SourceCursor cursor)
    {
        var x = cursor.ReadSingle();
        var y = cursor.ReadSingle();
        var z = cursor.ReadSingle();
        var w = cursor.ReadSingle();
        return (x, y, z, w);
    }
}

/// <summary>RectTransform anchor/pivot values, kept for later UI layout reconstruction.</summary>
public sealed record RectTransformValues(
    (float X, float Y) AnchorMin,
    (float X, float Y) AnchorMax,
    (float X, float Y) AnchoredPosition,
    (float X, float Y) SizeDelta,
    (float X, float Y) Pivot);
