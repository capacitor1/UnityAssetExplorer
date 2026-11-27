// Sprite field/version semantics: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Sprite;

/// <summary>
/// Reads Sprite render data through downscaleMultiplier. Physics/bone/editor trailers are not
/// needed for image export. Geometry is decoded only for Tight; vertex/index bytes remain slices.
/// </summary>
public sealed partial class SpriteView
{
    private SpriteView(SpriteInfo info) => Info = info;
    public SpriteInfo Info { get; }

    public static SpriteView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static SpriteView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.Sprite) throw new InvalidDataException($"Object {entry.PathId} is not a Sprite.");
        var version = UnityVersion.Parse(entry.File.UnityVersion);
        return ReadObjectCore(entry.Open(), version, entry.File.Index.Header.Version,
            entry.File.TargetPlatform, entry.File.Index.Header.Endianess != 0,
            entry.HasTypeTree ? entry.HasTypeField("m_IsPolygon") : version.AtLeast(5, 3) && !version.AtLeast(6000, 5),
            entry.HasTypeTree ? entry.HasTypeField("m_BlendShapes") : version.AtLeast(6000, 5), cancellationToken);
    }

    internal static SpriteView ReadObject(IRandomAccessSource source, UnityVersion version, uint fileVersion,
        int targetPlatform, bool bigEndian, CancellationToken cancellationToken = default)
        => ReadObjectCore(source, version, fileVersion, targetPlatform, bigEndian,
            version.AtLeast(5, 3) && !version.AtLeast(6000, 5), version.AtLeast(6000, 5), cancellationToken);

    private static SpriteView ReadObjectCore(IRandomAccessSource source, UnityVersion version, uint fileVersion,
        int targetPlatform, bool bigEndian, bool hasIsPolygon, bool hasBlendShapes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cursor = new SourceCursor(source, 0, source.Length,
            bigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian,
            bufferSize: (int)Math.Min(source.Length, 32 << 10), cancellationToken: cancellationToken);
        if (targetPlatform == -2) cursor.Skip(4 + 2 * (fileVersion < 14 ? 8 : 12));
        var name = cursor.ReadAlignedString();
        cursor.Skip(8); // rect x/y
        var rectWidth = cursor.ReadSingle();
        var rectHeight = cursor.ReadSingle();
        cursor.Skip(8); // offset
        if (version.AtLeast(4, 5)) cursor.Skip(16); // border
        var pixelsToUnits = cursor.ReadSingle();
        var pivot = HasPivot(version) ? ReadVector2(cursor) : new Vector2(0.5f);
        cursor.Skip(4); // extrude
        bool? isPolygon = hasIsPolygon ? cursor.ReadBoolean() : null;
        if (version.AtLeast(5, 3)) cursor.Align(4); // m_Extrude also carries Align when the bool is absent.
        SpriteRenderDataKey? key = null;
        var atlas = default(PPtr);
        if (version.AtLeast(2017))
        {
            key = new(new Guid(cursor.ReadBytes(16)), cursor.ReadInt64());
            var tags = cursor.ReadCount(4);
            for (var i = 0; i < tags; i++) cursor.ReadAlignedString();
            atlas = PPtr.Read(ref cursor, fileVersion);
        }
        var texture = PPtr.Read(ref cursor, fileVersion);
        var alpha = version.AtLeast(5, 2) ? PPtr.Read(ref cursor, fileVersion) : default;
        if (version.AtLeast(2019))
        {
            var count = cursor.ReadCount((fileVersion < 14 ? 8 : 12) + 1);
            for (var i = 0; i < count; i++)
            {
                PPtr.Read(ref cursor, fileVersion);
                cursor.ReadStringToNull(); // SecondarySpriteTexture names are C strings, not aligned strings.
            }
        }
        VertexDataLayout? layout = null;
        IRandomAccessSource? indexSource = null;
        SpriteSubMesh[] subMeshes = [];
        Vector2[]? legacyPositions = null;
        uint[]? legacyIndices = null;
        if (version.AtLeast(5, 6))
        {
            subMeshes = ReadSubMeshes(cursor, version);
            var size = cursor.ReadCount();
            if (size % 2 != 0) throw new InvalidDataException("Sprite index bytes do not contain complete UInt16 indices.");
            indexSource = cursor.ReadSlice(size);
            cursor.Align(4);
            layout = VertexDataReader.Read(ref cursor, version, $"Sprite '{name}'");
        }
        else
        {
            var hasUv = !version.AtLeast(4, 4);
            var count = cursor.ReadCount(hasUv ? 20 : 12);
            legacyPositions = new Vector2[ArrayCapacity.Length(count)];
            for (var i = 0; i < count; i++)
            {
                legacyPositions[i] = ReadVector2(cursor);
                cursor.Skip(hasUv ? 12 : 4); // Z and pre-4.4 UV
            }
            count = cursor.ReadCount(2);
            legacyIndices = new uint[ArrayCapacity.Length(count)];
            for (var i = 0; i < count; i++) legacyIndices[i] = cursor.ReadUInt16();
            cursor.Align(4);
        }
        if (version.AtLeast(2018))
        {
            cursor.Skip((long)cursor.ReadCount(64) * 64);
            if (!version.AtLeast(2018, 2)) cursor.Skip((long)cursor.ReadCount(32) * 32);
        }
        var blendShapes = hasBlendShapes ? ReadBlendShapes(cursor, source, layout?.VertexCount ?? 0, cancellationToken) : null;
        var x = cursor.ReadSingle(); var y = cursor.ReadSingle();
        var width = cursor.ReadSingle(); var height = cursor.ReadSingle();
        var offset = ReadVector2(cursor);
        if (version.AtLeast(5, 6)) cursor.Skip(8); // atlasRectOffset
        var settings = cursor.ReadUInt32();
        if (version.AtLeast(4, 5)) cursor.Skip(16); // uvTransform
        var multiplier = version.AtLeast(2017) ? cursor.ReadSingle() : 1;
        SpriteGeometry? geometry = null;
        if (((settings >> 1) & 1) == 0 || !atlas.IsNull)
        {
            if (layout is { VertexCount: > 0 } && indexSource is not null)
                geometry = ReadGeometry(layout, indexSource, subMeshes, version, bigEndian, cancellationToken);
            else if (legacyPositions is not null && legacyIndices is not null)
            {
                ValidateTriangles(legacyPositions.Length, legacyIndices);
                geometry = new(legacyPositions, legacyIndices);
            }
        }
        return new(new SpriteInfo(name, texture, alpha, atlas, x, y, width, height, settings, multiplier)
        {
            RenderDataKey = key, RectWidth = rectWidth, RectHeight = rectHeight,
            PixelsToUnits = pixelsToUnits, Pivot = pivot, TextureRectOffset = offset, Geometry = geometry,
            IsPolygon = isPolygon, BlendShapes = blendShapes, RenderDataBytesConsumed = cursor.Position,
        });
    }

    private static bool HasPivot(UnityVersion version)
        => version.AtLeast(5, 5) || (version.Major == 5 && version.Minor == 4 &&
            (version.Patch >= 2 || (version.Patch == 1 && version.ReleaseType == 'p' && version.ReleaseNumber >= 3)));

    private static Vector2 ReadVector2(SourceCursor cursor) => new(cursor.ReadSingle(), cursor.ReadSingle());
}
