// SpriteAtlas field/version semantics: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using System.Numerics;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Sprite;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.SpriteAtlas;

/// <summary>One atlas render-map value; its PPtrs are relative to the atlas file, not the Sprite file.</summary>
public sealed record SpriteAtlasRenderData(PPtr Texture, PPtr AlphaTexture, Vector4 TextureRect,
    Vector2 TextureRectOffset, Vector2 AtlasRectOffset, Vector4 UvTransform,
    float DownscaleMultiplier, uint SettingsRaw);

/// <summary>Standard SpriteAtlas packed-sprite table and exact GUID/local-id render-data map.</summary>
public sealed class SpriteAtlasView
{
    private SpriteAtlasView(string name, PPtr[] sprites, Dictionary<SpriteRenderDataKey, SpriteAtlasRenderData> data,
        string tag, bool variant)
    {
        Name = name;
        PackedSprites = Array.AsReadOnly(sprites);
        RenderData = data;
        Tag = tag;
        IsVariant = variant;
    }

    public string Name { get; }
    public IReadOnlyList<PPtr> PackedSprites { get; }
    public IReadOnlyDictionary<SpriteRenderDataKey, SpriteAtlasRenderData> RenderData { get; }
    public string Tag { get; }
    public bool IsVariant { get; }

    public static SpriteAtlasView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static SpriteAtlasView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.SpriteAtlas) throw new InvalidDataException($"Object {entry.PathId} is not a SpriteAtlas.");
        return ReadObject(entry.Open(), UnityVersion.Parse(entry.File.UnityVersion), entry.File.Index.Header.Version,
            entry.File.TargetPlatform, entry.File.Index.Header.Endianess != 0, cancellationToken);
    }

    /// <summary>Reads only reverse-link pointers, so a corrupt render map still belongs to its sprites.</summary>
    internal static PPtr[] ReadPackedSprites(AssetEntry entry, CancellationToken cancellationToken)
    {
        var source = entry.Open();
        var version = entry.File.Index.Header.Version;
        var cursor = new SourceCursor(source, 0, source.Length,
            entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            bufferSize: (int)Math.Min(source.Length, 32 << 10), cancellationToken: cancellationToken);
        if (entry.File.TargetPlatform == -2) cursor.Skip(4 + 2 * (version < 14 ? 8 : 12));
        cursor.ReadAlignedString();
        var count = cursor.ReadCount(version < 14 ? 8 : 12, trailingBytes: 4);
        var sprites = new PPtr[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++) sprites[i] = PPtr.Read(ref cursor, version);
        return sprites;
    }

    internal static SpriteAtlasView ReadObject(IRandomAccessSource source, UnityVersion version, uint fileVersion,
        int targetPlatform, bool bigEndian, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!version.AtLeast(2017)) throw new NotSupportedException("SpriteAtlas requires a 2017+ standard layout.");
        var cursor = new SourceCursor(source, 0, source.Length,
            bigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian,
            bufferSize: (int)Math.Min(source.Length, 32 << 10), cancellationToken: cancellationToken);
        var pointerBytes = fileVersion < 14 ? 8 : 12;
        if (targetPlatform == -2) cursor.Skip(4 + 2 * pointerBytes);
        var name = cursor.ReadAlignedString();
        var count = cursor.ReadCount(pointerBytes, trailingBytes: 4);
        var sprites = new PPtr[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++) sprites[i] = PPtr.Read(ref cursor, fileVersion);
        count = cursor.ReadCount(4, trailingBytes: 4);
        for (var i = 0; i < count; i++) cursor.ReadAlignedString(); // packed names/index table
        var minimumValue = pointerBytes * 2 + 48 + (version.AtLeast(2017, 2) ? 8 : 0) + (version.AtLeast(2020, 2) ? 4 : 0);
        count = cursor.ReadCount(24 + minimumValue, trailingBytes: 5);
        var data = new Dictionary<SpriteRenderDataKey, SpriteAtlasRenderData>(ArrayCapacity.Length(count));
        for (var i = 0; i < count; i++)
        {
            var key = new SpriteRenderDataKey(new Guid(cursor.ReadBytes(16)), cursor.ReadInt64());
            var texture = PPtr.Read(ref cursor, fileVersion);
            var alpha = PPtr.Read(ref cursor, fileVersion);
            var rect = ReadVector4(cursor);
            var offset = ReadVector2(cursor);
            var atlasOffset = version.AtLeast(2017, 2) ? ReadVector2(cursor) : default;
            var uv = ReadVector4(cursor);
            var multiplier = cursor.ReadSingle();
            var settings = cursor.ReadUInt32(); // Atlas order differs from SpriteRenderData.
            if (version.AtLeast(2020, 2))
            {
                var secondary = cursor.ReadCount(pointerBytes + 1);
                for (var j = 0; j < secondary; j++)
                {
                    PPtr.Read(ref cursor, fileVersion);
                    cursor.ReadStringToNull();
                }
                cursor.Align(4);
            }
            if (!data.TryAdd(key, new(texture, alpha, rect, offset, atlasOffset, uv, multiplier, settings)))
                throw new InvalidDataException($"SpriteAtlas '{name}' has duplicate render-data key {key} at 0x{cursor.Position:X}.");
        }
        var tag = cursor.ReadAlignedString();
        var variant = cursor.ReadBoolean();
        cursor.Align(4);
        if (cursor.Remaining != 0)
            throw new InvalidDataException($"SpriteAtlas '{name}' layout leaves {cursor.Remaining} bytes at 0x{cursor.Position:X}.");
        return new(name, sprites, data, tag, variant);
    }

    private static Vector2 ReadVector2(SourceCursor cursor) => new(cursor.ReadSingle(), cursor.ReadSingle());
    private static Vector4 ReadVector4(SourceCursor cursor)
        => new(cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle(), cursor.ReadSingle());
}
