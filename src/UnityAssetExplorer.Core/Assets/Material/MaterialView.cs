// Field order: AnimeStudio/Classes/Material.cs (MIT). See THIRD-PARTY-NOTICES.md.
using System.Text.Encodings.Web;
using System.Text.Json;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Material;

/// <summary>Physical TexEnv layout facts; opaque bytes have no inferred numeric meaning.</summary>
public static class MaterialLayoutHints
{
    public const string HasTexEnvOpaque4ByteTrailer = "material.hasTexEnvOpaque4ByteTrailer";
    public const string HasUvSetIndex = "material.hasUvSetIndex";
    public const string HasSubsurfaceProfile = "material.hasSubsurfaceProfile";
    /// <summary>A UInt32 enabled-pass mask follows the disabled-shader-pass list.</summary>
    public const string HasEnabledPassMask = "material.hasEnabledPassMask";
}

/// <summary>One <c>m_TexEnvs</c> entry: a texture reference plus its tiling/offset.</summary>
public sealed record MaterialTexture(
    string Name,
    PPtr Texture,
    float ScaleX,
    float ScaleY,
    float OffsetX,
    float OffsetY)
{
    /// <summary>Borrowed four-byte slice after offset, when explicitly present in this layout.</summary>
    public IRandomAccessSource? OpaqueTrailer { get; init; }
}

/// <summary>One <c>m_Ints</c> entry (2021.1+).</summary>
public sealed record MaterialInt(string Name, int Value);

/// <summary>One <c>m_Floats</c> entry.</summary>
public sealed record MaterialFloat(string Name, float Value);

/// <summary>One <c>m_Colors</c> entry.</summary>
public sealed record MaterialColor(string Name, float R, float G, float B, float A);

/// <summary>
/// The readable part of a <c>Material</c>. Shader bytecode is not touched; the shader is kept as a
/// pointer so the JSON can be resolved against the catalog.
/// </summary>
public sealed record MaterialInfo(
    string Name,
    PPtr Shader,
    IReadOnlyList<string> ValidKeywords,
    IReadOnlyList<string> InvalidKeywords,
    string? LegacyShaderKeywords,
    uint LightmapFlags,
    bool EnableInstancingVariants,
    int CustomRenderQueue,
    IReadOnlyList<KeyValuePair<string, string>> StringTagMap,
    IReadOnlyList<string> DisabledShaderPasses,
    IReadOnlyList<MaterialTexture> Textures,
    IReadOnlyList<MaterialInt> Ints,
    IReadOnlyList<MaterialFloat> Floats,
    IReadOnlyList<MaterialColor> Colors)
{
    public IReadOnlyList<KeyValuePair<string, string>> BuildTextureStacks { get; init; } = [];
}

/// <summary>
/// A Material body, serialized the way AnimeStudio does it (JSON). Field order follows
/// <c>AnimeStudio/Classes/Material.cs</c>; extensions require explicit field-presence hints.
/// </summary>
public sealed class MaterialView
{
    private MaterialView(MaterialInfo info, long serializedBytesConsumed)
    {
        Info = info;
        SerializedBytesConsumed = serializedBytesConsumed;
    }

    public MaterialInfo Info { get; }

    public long SerializedBytesConsumed { get; }
    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();

    public static MaterialView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static MaterialView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.ClassId != (int)Formats.SerializedFile.ClassId.Material)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a Material.");
        }

        return ReadObject(
            entry.Open(),
            UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version,
            entry.File.Index.Header.Endianess != 0,
            entry.File.TargetPlatform, entry.Hints,
            entry.HasTypeTree ? entry.HasTypeField("m_BuildTextureStacks") : null,
            entry.HasTypeTree ? entry.HasTypeField("m_UVSetIndex") : null,
            entry.HasTypeTree ? entry.HasTypeField("m_SubsurfaceProfile") : null,
            cancellationToken);
    }

    /// <summary>Test seam: parses an object payload without a full SerializedFile.</summary>
    internal static MaterialView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint serializedFileVersion,
        bool bigEndian,
        int targetPlatform,
        AssetHints? hints = null,
        bool? hasBuildTextureStacks = null,
        bool? hasUvSetIndex = null,
        bool? hasSubsurfaceProfile = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();

        var order = bigEndian ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        // A buffered cursor keeps the many tiny string/scalar reads of the property sheets from
        // turning into one random read each; Mesh/GameObject readers use the same strategy.
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 32768), cancellationToken: cancellationToken);
        var fileVersion = serializedFileVersion;

        SerializedObjectHeader.SkipEditorExtension(cursor, fileVersion, targetPlatform);

        var name = cursor.ReadAlignedString();

        var shader = PPtr.Read(ref cursor, fileVersion);

        if (version.AtLeast(4, 1) && !version.AtLeast(5, 0))
        {
            ReadStringArray(ref cursor);
        }

        IReadOnlyList<string> validKeywords = [];
        IReadOnlyList<string> invalidKeywords = [];
        string? legacyKeywords = null;
        if (version.AtLeast(2021, 3))
        {
            validKeywords = ReadStringArray(ref cursor);
            invalidKeywords = ReadStringArray(ref cursor);
        }
        else if (version.AtLeast(5, 0))
        {
            legacyKeywords = cursor.ReadAlignedString();
        }

        var lightmapFlags = version.AtLeast(5, 0) ? cursor.ReadUInt32() : 0u;

        var enableInstancingVariants = false;
        if (version.AtLeast(5, 6))
        {
            enableInstancingVariants = cursor.ReadBoolean();
            cursor.Align(4);
        }

        var customRenderQueue = version.AtLeast(4, 3) ? cursor.ReadInt32() : 0;

        var stringTagMap = new List<KeyValuePair<string, string>>();
        if (version.AtLeast(5, 1))
        {
            var tagCount = cursor.ReadCount(8);
            stringTagMap.Capacity = tagCount;
            for (var i = 0; i < tagCount; i++)
            {
                var key = cursor.ReadAlignedString();
                var value = cursor.ReadAlignedString();
                stringTagMap.Add(new KeyValuePair<string, string>(key, value));
            }
        }

        IReadOnlyList<string> disabledShaderPasses = [];
        if (version.AtLeast(5, 6))
        {
            disabledShaderPasses = ReadStringArray(ref cursor);
        }

        if (hints?.GetBool(MaterialLayoutHints.HasEnabledPassMask) == true)
            cursor.Skip(4); // m_EnabledPassMask

        var textures = new List<MaterialTexture>();
        var hasOpaqueTexEnvTrailer = hints?.GetBool(MaterialLayoutHints.HasTexEnvOpaque4ByteTrailer) == true;
        var hasTextureUvSet = hasUvSetIndex ?? hints?.GetBool(MaterialLayoutHints.HasUvSetIndex) == true;
        var hasSubsurface = hasSubsurfaceProfile ?? hints?.GetBool(MaterialLayoutHints.HasSubsurfaceProfile) == true;
        var pptrSize = fileVersion >= 14 ? 12 : 8;
        var hasInts = version.AtLeast(2021, 1);
        var hasStacks = hasBuildTextureStacks ?? version.AtLeast(2020);
        var sheetTailBytes = 8 + (hasInts ? 4 : 0) + (hasStacks ? 4 : 0) + (hasSubsurface ? pptrSize : 0);
        var textureStride = 4 + pptrSize + 16 + (hasOpaqueTexEnvTrailer ? 4 : 0) + (hasTextureUvSet ? 4 : 0);
        var textureCount = cursor.ReadCount(textureStride, trailingBytes: sheetTailBytes);
        textures.Capacity = textureCount;
        for (var i = 0; i < textureCount; i++)
        {
            var propertyName = cursor.ReadAlignedString();
            var texture = PPtr.Read(ref cursor, fileVersion);
            var scaleX = cursor.ReadSingle();
            var scaleY = cursor.ReadSingle();
            var offsetX = cursor.ReadSingle();
            var offsetY = cursor.ReadSingle();
            // The reference reader names this slot but only reads bytes. Keep the bytes rather
            // than inventing a float/int interpretation or replacing it with a tail skip.
            var opaque = hasOpaqueTexEnvTrailer ? cursor.ReadSlice(4) : null;
            if (hasTextureUvSet) cursor.Skip(4); // m_UVSetIndex
            textures.Add(new MaterialTexture(propertyName, texture, scaleX, scaleY, offsetX, offsetY)
            { OpaqueTrailer = opaque });
        }

        var ints = new List<MaterialInt>();
        if (hasInts)
        {
            var intCount = cursor.ReadCount(8, trailingBytes: 8 + (hasStacks ? 4 : 0));
            ints.Capacity = intCount;
            for (var i = 0; i < intCount; i++)
            {
                var propertyName = cursor.ReadAlignedString();
                ints.Add(new MaterialInt(propertyName, cursor.ReadInt32()));
            }
        }

        var floats = new List<MaterialFloat>();
        var floatCount = cursor.ReadCount(8, trailingBytes: 4 + (hasStacks ? 4 : 0) + (hasSubsurface ? pptrSize : 0));
        floats.Capacity = floatCount;
        for (var i = 0; i < floatCount; i++)
        {
            var propertyName = cursor.ReadAlignedString();
            floats.Add(new MaterialFloat(propertyName, cursor.ReadSingle()));
        }

        var colors = new List<MaterialColor>();
        var colorCount = cursor.ReadCount(20, trailingBytes: (hasStacks ? 4 : 0) + (hasSubsurface ? pptrSize : 0));
        colors.Capacity = colorCount;
        for (var i = 0; i < colorCount; i++)
        {
            var propertyName = cursor.ReadAlignedString();
            colors.Add(new MaterialColor(
                propertyName,
                cursor.ReadSingle(),
                cursor.ReadSingle(),
                cursor.ReadSingle(),
                cursor.ReadSingle()));
        }

        if (hasSubsurface) PPtr.Read(ref cursor, fileVersion); // m_SubsurfaceProfile

        var stacks = new List<KeyValuePair<string, string>>();
        if (hasStacks)
        {
            // Standard TypeTree declares BuildTextureStackReference {groupName, itemName}.
            var stackCount = cursor.ReadCount(8);
            stacks.Capacity = stackCount;
            for (var i = 0; i < stackCount; i++)
                stacks.Add(new(cursor.ReadAlignedString(), cursor.ReadAlignedString()));
        }
        if (cursor.Remaining != 0)
            throw new InvalidDataException($"Material '{name}' layout consumed {cursor.Position} of {cursor.Length} bytes.");

        return new MaterialView(new MaterialInfo(
            name,
            shader,
            validKeywords,
            invalidKeywords,
            legacyKeywords,
            lightmapFlags,
            enableInstancingVariants,
            customRenderQueue,
            stringTagMap,
            disabledShaderPasses,
            textures,
            ints,
            floats,
            colors) { BuildTextureStacks = stacks }, cursor.Position);
    }

    /// <summary>
    /// Writes the material as indented JSON. Property sheets stay arrays of <c>{name, value}</c>
    /// objects rather than maps, so duplicate property names survive a round trip.
    /// </summary>
    public void WriteJson(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        WriteJson(stream);
    }

    /// <summary>Writes the same JSON to a caller-owned stream; the stream is not closed.</summary>
    public void WriteJson(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        var info = Info;

        writer.WriteStartObject();
        writer.WriteString("m_Name", info.Name);
        WritePptr(writer, "m_Shader", info.Shader);

        writer.WriteStartArray("m_ValidKeywords");
        foreach (var keyword in info.ValidKeywords)
        {
            writer.WriteStringValue(keyword);
        }

        writer.WriteEndArray();

        writer.WriteStartArray("m_InvalidKeywords");
        foreach (var keyword in info.InvalidKeywords)
        {
            writer.WriteStringValue(keyword);
        }

        writer.WriteEndArray();

        if (info.LegacyShaderKeywords is not null)
        {
            writer.WriteString("m_ShaderKeywords", info.LegacyShaderKeywords);
        }

        writer.WriteNumber("m_LightmapFlags", info.LightmapFlags);
        writer.WriteBoolean("m_EnableInstancingVariants", info.EnableInstancingVariants);
        writer.WriteNumber("m_CustomRenderQueue", info.CustomRenderQueue);

        writer.WriteStartArray("stringTagMap");
        foreach (var pair in info.StringTagMap)
        {
            writer.WriteStartObject();
            writer.WriteString("first", pair.Key);
            writer.WriteString("second", pair.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("m_DisabledShaderPasses");
        foreach (var pass in info.DisabledShaderPasses)
        {
            writer.WriteStringValue(pass);
        }

        writer.WriteEndArray();

        writer.WriteStartObject("m_SavedProperties");

        writer.WriteStartArray("m_TexEnvs");
        foreach (var texture in info.Textures)
        {
            writer.WriteStartObject();
            writer.WriteString("first", texture.Name);
            writer.WriteStartObject("second");
            WritePptr(writer, "m_Texture", texture.Texture);
            WriteVector2(writer, "m_Scale", texture.ScaleX, texture.ScaleY);
            WriteVector2(writer, "m_Offset", texture.OffsetX, texture.OffsetY);
            if (texture.OpaqueTrailer is { } opaque)
                WriteOpaqueTexEnvTrailer(writer, opaque);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("m_Ints");
        foreach (var item in info.Ints)
        {
            writer.WriteStartObject();
            writer.WriteString("first", item.Name);
            writer.WriteNumber("second", item.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("m_Floats");
        foreach (var item in info.Floats)
        {
            writer.WriteStartObject();
            writer.WriteString("first", item.Name);
            writer.WriteNumber("second", item.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteStartArray("m_Colors");
        foreach (var item in info.Colors)
        {
            writer.WriteStartObject();
            writer.WriteString("first", item.Name);
            writer.WriteStartObject("second");
            writer.WriteNumber("r", item.R);
            writer.WriteNumber("g", item.G);
            writer.WriteNumber("b", item.B);
            writer.WriteNumber("a", item.A);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WriteEndObject(); // m_SavedProperties
        if (info.BuildTextureStacks.Count != 0)
        {
            writer.WriteStartArray("m_BuildTextureStacks");
            foreach (var item in info.BuildTextureStacks)
            {
                writer.WriteStartObject();
                writer.WriteString("groupName", item.Key);
                writer.WriteString("itemName", item.Value);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private static string[] ReadStringArray(ref SourceCursor cursor)
    {
        var count = cursor.ReadCount(4);
        var values = new string[ArrayCapacity.Length(count)];
        for (var i = 0; i < count; i++)
        {
            values[i] = cursor.ReadAlignedString();
        }

        return values;
    }

    private static void WriteOpaqueTexEnvTrailer(Utf8JsonWriter writer, IRandomAccessSource source)
    {
        Span<byte> bytes = stackalloc byte[4];
        source.ReadExactly(0, bytes);
        writer.WriteBase64String("opaqueTrailingBytes", bytes);
    }

    private static void WritePptr(Utf8JsonWriter writer, string name, PPtr pptr)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("m_FileID", pptr.FileId);
        writer.WriteNumber("m_PathID", pptr.PathId);
        writer.WriteEndObject();
    }

    private static void WriteVector2(Utf8JsonWriter writer, string name, float x, float y)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("x", x);
        writer.WriteNumber("y", y);
        writer.WriteEndObject();
    }
}
