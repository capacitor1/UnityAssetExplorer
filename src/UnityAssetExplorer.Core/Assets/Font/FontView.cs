using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.Font;

/// <summary>
/// A Unity <c>Font</c> (class 128) with its embedded TrueType/OpenType payload. The payload is a
/// source slice: it is never copied into a managed array, and only the layout fields needed to find
/// it are read.
/// </summary>
public sealed class FontView
{
    private readonly IRandomAccessSource _source;

    private FontView(
        IRandomAccessSource source,
        string name,
        long dataOffset,
        long dataLength,
        bool isOpenType,
        IReadOnlyList<FontGlyph> glyphs,
        PPtr defaultMaterial,
        PPtr texture)
    {
        _source = source;
        Name = name;
        DataOffset = dataOffset;
        DataLength = dataLength;
        IsOpenType = isOpenType;
        Glyphs = glyphs;
        DefaultMaterial = defaultMaterial;
        Texture = texture;
    }

    public string Name { get; }

    /// <summary>Offset of the embedded font bytes inside the serialized object.</summary>
    public long DataOffset { get; }

    public long DataLength { get; }

    /// <summary>True when <see cref="DataLength"/> carries an embedded TrueType/OpenType program.</summary>
    public bool HasEmbeddedData => DataLength > 0;

    /// <summary>
    /// A legacy/custom bitmap font: no font program, but glyph rectangles sampling a texture atlas
    /// (either <see cref="Texture"/> or the material's <c>_MainTex</c>).
    /// </summary>
    public bool IsBitmap => DataLength == 0 && Glyphs.Count > 0;

    /// <summary>Serialized <c>m_CharacterRects</c>; also present for embedded fonts.</summary>
    public IReadOnlyList<FontGlyph> Glyphs { get; }

    /// <summary>Material that normally owns the atlas texture for a custom bitmap font.</summary>
    public PPtr DefaultMaterial { get; }

    /// <summary>Direct atlas texture reference; often null for custom fonts.</summary>
    public PPtr Texture { get; }

    /// <summary>The object source that holds the embedded payload; never owned by this view.</summary>
    public IRandomAccessSource Source => _source;

    /// <summary>True when the payload starts with <c>OTTO</c>; otherwise it is treated as TrueType.</summary>
    public bool IsOpenType { get; }

    public string Extension => IsOpenType ? ".otf" : ".ttf";

    public static FontView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static FontView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.Font)
        {
            throw new InvalidDataException($"Object {entry.PathId} is not a Font.");
        }

        var source = entry.Open();
        var order = entry.File.Index.Header.Endianess != 0 ? ByteOrder.BigEndian : ByteOrder.LittleEndian;
        return ReadObject(source, UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version, order, cancellationToken);
    }

    /// <summary>Test seam: parses an object payload without a full SerializedFile.</summary>
    internal static FontView ReadObject(
        IRandomAccessSource source,
        UnityVersion version,
        uint fileVersion,
        ByteOrder order,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var cursor = new SourceCursor(source, 0, source.Length, order, bufferSize: 32 << 10,
            cancellationToken: cancellationToken);

        var name = cursor.ReadAlignedString();
        string? systemFamily = null;
        PPtr defaultMaterial = default;
        PPtr texture = default;
        var grouped = version.AtLeast(5, 5);
        if (grouped)
        {
            cursor.Skip(4); // m_LineSpacing
            defaultMaterial = PPtr.Read(ref cursor, fileVersion);
            cursor.Skip(4); // m_FontSize
            texture = PPtr.Read(ref cursor, fileVersion);
            cursor.Align(4);
        }

        cursor.Skip(4); // m_AsciiStartOffset
        if (!version.AtLeast(4))
        {
            cursor.Skip(8); // m_FontCountX / m_FontCountY
            if (version.Major < 2 || (version.Major == 2 && version.Minor < 1))
            {
                cursor.Skip(1); // m_GridFont (grid-font-first builds)
            }
        }

        if (!version.AtLeast(5, 3))
        {
            cursor.Skip(4); // m_Kerning
        }

        if (version.AtLeast(5, 3))
        {
            cursor.Skip(4); // m_Tracking
        }

        if (!grouped)
        {
            cursor.Skip(4); // m_LineSpacing
        }

        if (version.AtLeast(4))
        {
            cursor.Skip(8); // m_CharacterSpacing / m_CharacterPadding
        }
        else
        {
            var perCharacter = ReadCount(ref cursor, "m_PerCharacterKerning");
            var pairSize = version.Major >= 2 && (version.Major > 2 || version.Minor >= 1) ? 8 : 5;
            cursor.Skip((long)perCharacter * pairSize);
        }

        cursor.Skip(4); // m_ConvertCase
        if (!grouped)
        {
            defaultMaterial = PPtr.Read(ref cursor, fileVersion);
        }

        var characters = ReadCount(ref cursor, "m_CharacterRects");
        // CharacterInfo is 40 bytes before Unity 4 and 41 bytes (44-byte aligned) afterwards.
        // Validate the declared count against the remaining payload before allocating the array.
        cursor.ValidateCount(characters, version.AtLeast(4) ? 44 : 40);
        FontGlyph[] glyphs = characters == 0 ? [] : new FontGlyph[characters];
        for (var i = 0; i < characters; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = cursor.ReadUInt32();
            var uvX = cursor.ReadSingle();
            var uvY = cursor.ReadSingle();
            var uvWidth = cursor.ReadSingle();
            var uvHeight = cursor.ReadSingle();
            var vertX = cursor.ReadSingle();
            var vertY = cursor.ReadSingle();
            var vertWidth = cursor.ReadSingle();
            var vertHeight = cursor.ReadSingle();
            var advance = cursor.ReadSingle();
            var flipped = version.AtLeast(4) && cursor.ReadBoolean();
            if (version.AtLeast(4))
            {
                // CharacterInfo is 41 serialized bytes and is padded to a 4-byte stride.
                cursor.Align(4);
            }
            glyphs[i] = new FontGlyph(index, uvX, uvY, uvWidth, uvHeight,
                vertX, vertY, vertWidth, vertHeight, advance, flipped);
        }

        if (!grouped)
        {
            texture = PPtr.Read(ref cursor, fileVersion);
        }

        var kerning = ReadCount(ref cursor, "m_KerningValues");
        cursor.Skip((long)kerning * 8);

        if (version.AtLeast(4))
        {
            cursor.Skip(4); // m_PixelScale
            cursor.Align(4);
        }

        if (!version.AtLeast(4) && version.Major >= 2 && !(version.Major == 2 && version.Minor < 1))
        {
            cursor.Skip(1); // m_GridFont
            if (version.AtLeast(3))
            {
                cursor.Align(4);
            }
        }

        if (!version.AtLeast(3))
        {
            // Fonts before 3.0 only carry glyph metadata; there is nothing to export.
            if (cursor.Position != cursor.Length)
            {
                throw new InvalidDataException(
                    $"Font layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                    "the object does not match the known Font layout.");
            }

            throw new EmptyAssetException($"Font '{name}' predates embedded font data.");
        }

        var dataLength = ReadCount(ref cursor, "m_FontData");
        var dataOffset = cursor.Position;
        cursor.Skip(dataLength);
        cursor.Align(4);

        if (!grouped)
        {
            cursor.Skip(4); // m_FontSize
        }

        cursor.Skip(4); // m_Ascent
        if (version.AtLeast(5, 4))
        {
            cursor.Skip(4); // m_Descent
        }

        if (version.AtLeast(3))
        {
            cursor.Skip(4); // m_DefaultStyle
            var fontNames = ReadCount(ref cursor, "m_FontNames");
            cursor.ValidateCount(fontNames, 4);
            for (var i = 0; i < fontNames; i++)
            {
                var fontName = cursor.ReadAlignedString();
                if (systemFamily is null && !string.IsNullOrWhiteSpace(fontName)) systemFamily = fontName;
            }
        }

        if (version.AtLeast(4))
        {
            var fallback = ReadCount(ref cursor, "m_FallbackFonts");
            cursor.Skip((long)fallback * PptrSize(fileVersion));
            cursor.Align(4);
            cursor.Skip(4); // m_FontRenderingMode
        }

        if (HasUseLegacyBoundsCalculation(version))
        {
            cursor.Skip(1);
        }

        if (version.AtLeast(2018, 1))
        {
            cursor.Skip(1); // m_ShouldRoundAdvanceValue
        }

        if (cursor.Position != cursor.Length)
        {
            throw new InvalidDataException(
                $"Font layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                "the object does not match the known Font layout.");
        }

        if (dataLength <= 0)
        {
            // A Font without m_FontData can still be a custom bitmap font: glyph rectangles sample
            // a texture atlas referenced by m_Texture or the default material's _MainTex.
            if (glyphs.Length > 0)
            {
                return new FontView(source, name, 0, 0, false, glyphs, defaultMaterial, texture);
            }
            // Otherwise it is a reference to an installed font family: Unity resolves m_FontNames
            // (typically the OS family such as "Arial") at runtime, so there are no bytes to export
            // and no layout error. Report the family instead of failing the object.
            throw new EmptyAssetException(
                string.IsNullOrWhiteSpace(systemFamily)
                    ? $"Font '{name}' has no embedded font data, no glyph atlas and names no system font family."
                    : $"Font '{name}' references installed system font '{systemFamily}'; it has no embedded data to export.")
            {
                IsExternalReference = !string.IsNullOrWhiteSpace(systemFamily),
            };
        }

        Span<byte> magic = stackalloc byte[4];
        var magicLength = (int)Math.Min(4, dataLength);
        source.ReadExactly(dataOffset, magic[..magicLength]);
        var openType = magicLength == 4 && magic[0] == (byte)'O' && magic[1] == (byte)'T' &&
                       magic[2] == (byte)'T' && magic[3] == (byte)'O';
        return new FontView(source, name, dataOffset, dataLength, openType, glyphs, defaultMaterial, texture);
    }

    /// <summary>Copies the embedded TTF/OTF bytes to a caller-owned stream without materializing them.</summary>
    public void CopyTo(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        new SourceSlice(_source, DataOffset, DataLength).CopyTo(destination, cancellationToken);
    }

    public long Export(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var output = File.Create(path);
        CopyTo(output, cancellationToken);
        return output.Length;
    }

    private static int PptrSize(uint fileVersion) => fileVersion >= 14 ? 12 : 8;

    private static int ReadCount(ref SourceCursor cursor, string field)
    {
        var count = cursor.ReadInt32();
        if (count < 0)
        {
            throw new InvalidDataException($"Negative {field} count {count}.");
        }

        return count;
    }

    /// <summary>True for the versions that write <c>m_UseLegacyBoundsCalculation</c>.</summary>
    internal static bool HasUseLegacyBoundsCalculation(UnityVersion version)
    {
        if (version.AtLeast(2018))
        {
            return true;
        }

        if (version.AtLeast(2017, 3))
        {
            return true;
        }

        if (version.Major == 2017)
        {
            return version.Minor == 2 || (version.Minor == 1 && version.Patch >= 2);
        }

        return version.Major == 5 && version.Minor >= 6 &&
               (version.Minor > 6 || version.Patch >= 4);
    }
}

/// <summary>One serialized <c>CharacterInfo</c> entry: atlas UVs, pixel rect and advance.</summary>
public readonly record struct FontGlyph(
    uint Index,
    float UvX,
    float UvY,
    float UvWidth,
    float UvHeight,
    float VertX,
    float VertY,
    float VertWidth,
    float VertHeight,
    float Advance,
    bool Flipped);

