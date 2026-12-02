// IndexObject field/name associations: AnimeStudio/Classes/IndexObject.cs and Studio.cs (MIT).
// Shared by HoYoverse game plugins; the map key encoding is a per-game fact supplied by the plugin.
using System.Globalization;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.IO.Buffers;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Games.Hoyoverse.Assets;

/// <summary>Physical encoding of each IndexObject map key.</summary>
public enum IndexObjectNameFormat
{
    /// <summary>Unity aligned string (GI Live and other HoYoverse titles).</summary>
    AlignedString,
    /// <summary>Plain UInt32 printed as eight lowercase hexadecimal digits (Petit Planet).</summary>
    HexUInt32,
}

internal sealed class HoyoIndexObjectEnricher(int indexObjectClassId, IndexObjectNameFormat nameFormat)
    : IFileCatalogEnricher
{
    public string Name => "hoyoverse.index-object-names";

    public void Apply(AssetCatalog catalog, DiagnosticBag diagnostics, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(diagnostics);
        foreach (var file in catalog.Files)
        {
            var result = ReadFile(catalog, file, cancellationToken);
            foreach (var diagnostic in result.Diagnostics) diagnostics.Add(diagnostic);
            foreach (var name in result.Names) catalog.SetAssetName(name.Entry, name.Name);
        }
    }

    public CatalogFileEnrichment ReadFile(AssetCatalog catalog, AssetFile file,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(file);
        var recovered = new List<CatalogAssetName>();
        var diagnostics = new List<Diagnostic>();
        foreach (var index in catalog.OfClass(indexObjectClassId, file))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var source = index.Open(); var version = index.File.Index.Header.Version;
                var cursor = new SourceCursor(source, 0, source.Length,
                    index.File.Index.Header.Endianess == 0 ? ByteOrder.LittleEndian : ByteOrder.BigEndian,
                    bufferSize: (int)Math.Min(source.Length, 32 << 10), cancellationToken: cancellationToken);
                if (index.File.TargetPlatform == -2)
                {
                    // m_ObjectHideFlags plus the stock editor extension's two PPtrs (8 or 12 bytes each).
                    var pptrSize = version < 14 ? 8 : 12;
                    cursor.Skip(4 + pptrSize * 2);
                }

                cursor.ReadAlignedString();
                var entryStride = 4 + (version < 14 ? 8 : 12) + 8;
                var count = cursor.ReadCount(entryStride);
                var names = new List<CatalogAssetName>(count);
                for (var i = 0; i < count; i++)
                {
                    var name = nameFormat == IndexObjectNameFormat.HexUInt32
                        ? cursor.ReadUInt32().ToString("x8", CultureInfo.InvariantCulture)
                        : cursor.ReadAlignedString();
                    var pointer = PPtr.Read(ref cursor, version);
                    _ = cursor.ReadUInt64();
                    var target = catalog.Resolve(pointer, index.File);
                    if (target is not null && name.Length != 0) names.Add(new(target, name));
                }
                if (cursor.Remaining != 0) throw new InvalidDataException("IndexObject has bytes outside its declared map.");
                recovered.EnsureCapacity(ArrayCapacity.Length(checked((long)recovered.Count + names.Count)));
                recovered.AddRange(names);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
                OverflowException or NotSupportedException or UnauthorizedAccessException)
            {
                diagnostics.Add(new(DiagnosticSeverity.Warning, $"IndexObject name recovery failed: {ex.Message}", index.File.DisplayPath, index.Info.DataOffset, index.PathId, ex));
            }
        }
        return new(recovered, diagnostics);
    }
}

