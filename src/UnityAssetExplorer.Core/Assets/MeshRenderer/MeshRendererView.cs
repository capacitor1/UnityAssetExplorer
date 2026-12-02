// Standard layout: AnimeStudio/AssetStudio (MIT). See THIRD-PARTY-NOTICES.md.
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Assets.MeshRenderer;

/// <summary>Explicitly declared unknown tail size; it never substitutes for middle Renderer fields.</summary>
public static class MeshRendererLayoutHints
{
    public const string OpaqueTrailerSize = "meshRenderer.opaqueTrailerSize";
    /// <summary>A second mesh PPtr (<c>m_EnlightenVertexStream</c>) follows the additional streams.</summary>
    public const string HasEnlightenVertexStream = "meshRenderer.hasEnlightenVertexStream";
}

public sealed class MeshRendererView
{
    internal MeshRendererView(PPtr gameObject, bool enabled, IReadOnlyList<PPtr> materials,
        PPtr additionalVertexStreams, PPtr enlightenVertexStream)
        : this(new RendererData(gameObject, enabled, materials, 0, 0, default, []),
            additionalVertexStreams, enlightenVertexStream)
    { }

    private MeshRendererView(RendererData renderer, PPtr additional, PPtr enlighten,
        IRandomAccessSource? opaqueTrailer = null, long serializedBytesConsumed = 0)
    {
        Renderer = renderer; AdditionalVertexStreams = additional; EnlightenVertexStream = enlighten;
        OpaqueTrailer = opaqueTrailer; SerializedBytesConsumed = serializedBytesConsumed;
    }
    public RendererData Renderer { get; }
    public PPtr GameObject => Renderer.GameObject;
    public bool Enabled => Renderer.Enabled;
    public IReadOnlyList<PPtr> Materials => Renderer.Materials;
    public PPtr AdditionalVertexStreams { get; }
    public PPtr EnlightenVertexStream { get; }
    /// <summary>Borrowed unknown bytes, retained only when their exact size is declared by the layout.</summary>
    public IRandomAccessSource? OpaqueTrailer { get; }
    public long SerializedBytesConsumed { get; }
    /// <summary>Plugin-owned private fields; Core consumers never inspect this bag.</summary>
    public AssetExtensionBag Extensions { get; } = new();

    public static MeshRendererView Read(AssetEntry entry, CancellationToken cancellationToken = default)
        => AssetReadDispatcher.Read(entry, () => ReadStandard(entry, cancellationToken), cancellationToken);

    public static MeshRendererView ReadStandard(AssetEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.ClassId != (int)ClassId.MeshRenderer)
            throw new InvalidDataException($"Object {entry.PathId} is not a MeshRenderer.");
        return ReadObject(entry.Open(), UnityVersion.Parse(entry.File.UnityVersion),
            entry.File.Index.Header.Version, entry.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
            entry.File.TargetPlatform, entry.Hints, cancellationToken);
    }

    internal static MeshRendererView ReadObject(IRandomAccessSource source, UnityVersion version,
        uint fileVersion, ByteOrder order, int targetPlatform = 19, AssetHints? hints = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        var trailerSize = hints?.GetInt(MeshRendererLayoutHints.OpaqueTrailerSize) ?? 0;
        ArgumentOutOfRangeException.ThrowIfNegative(trailerSize);
        var cursor = new SourceCursor(source, 0, source.Length, order,
            bufferSize: (int)Math.Min(source.Length, 4096), cancellationToken: cancellationToken);
        var pptrSize = fileVersion >= 14 ? 12 : 8;
        var hasEnlighten = version.AtLeast(2023, 2) ||
            hints?.GetBool(MeshRendererLayoutHints.HasEnlightenVertexStream) == true;
        var renderer = RendererReader.Read(cursor, version, fileVersion, targetPlatform, hints,
            (hasEnlighten ? pptrSize * 2L : pptrSize) + trailerSize);
        var additional = PPtr.Read(ref cursor, fileVersion);
        // 2023.2+ always serializes m_EnlightenVertexStream. Some 2022.3 player builds
        // serialize the same trailing PPtr as well; accept it only when exactly one pointer
        // (plus any explicitly declared opaque trailer) remains, unless the TypeTree declares it.
        var enlighten = hasEnlighten
            ? PPtr.Read(ref cursor, fileVersion)
            : cursor.Remaining == pptrSize + trailerSize
                ? PPtr.Read(ref cursor, fileVersion)
                : default;
        var padding = cursor.Remaining - trailerSize;
        if (padding is < 0 or > 3)
            throw new InvalidDataException($"MeshRenderer layout consumed {cursor.Position} of {cursor.Length} bytes; " +
                $"expected exactly {trailerSize} declared opaque trailer bytes.");
        var trailer = trailerSize == 0 ? null : cursor.ReadSlice(trailerSize);
        var consumed = cursor.Position;
        cursor.Skip(padding); // Unity's 4-byte object alignment, included in the serialized size
        return new(renderer, additional, enlighten, trailer, consumed);
    }
}
