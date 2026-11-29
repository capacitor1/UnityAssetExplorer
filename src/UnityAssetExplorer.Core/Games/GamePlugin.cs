using System.Collections.ObjectModel;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Session;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.Core.Games;

/// <summary>Immutable ordered capabilities. Only this layer assigns meaning to game identities.</summary>
public sealed class GamePlugin
{
    public GamePlugin(string id, string displayName, IEnumerable<IContainerHandler> containers,
        ISerializedFilePolicy? serializedFilePolicy = null, AssetHints? hints = null,
        IAssetHintProvider? hintProvider = null, IEnumerable<IAssetExporter>? exporters = null,
        IEnumerable<ICatalogEnricher>? catalogEnrichers = null,
        IEnumerable<IAssetPreviewProvider>? previews = null,
        IEnumerable<IInlineAssetTextProvider>? inlineTextProviders = null,
        IEnumerable<IAssetTypePlugin>? typePlugins = null, string? fixedUnityVersion = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(containers);
        Id = id;
        DisplayName = displayName;
        FixedUnityVersion = string.IsNullOrWhiteSpace(fixedUnityVersion) ? null : fixedUnityVersion;
        Containers = Array.AsReadOnly(containers.ToArray());
        SerializedFilePolicy = serializedFilePolicy ?? new StandardSerializedFilePolicy();
        Hints = hints ?? AssetHints.Empty;
        HintProvider = hintProvider;
        Exporters = Freeze(exporters);
        CatalogEnrichers = Freeze(catalogEnrichers);
        Previews = Freeze(previews);
        InlineTextProviders = Freeze(inlineTextProviders);
        TypePlugins = Freeze(typePlugins);
        // Two handlers for the same class id would make dispatch ambiguous.
        if (!HasUniqueClassIds(Exporters.Select(static exporter => exporter.ClassId)))
            throw new ArgumentException("A plugin cannot register the same export class twice.", nameof(exporters));
        if (!HasUniqueClassIds(Previews.Select(static preview => preview.ClassId)))
            throw new ArgumentException("A plugin cannot register the same preview class twice.", nameof(previews));
    }

    private static ReadOnlyCollection<T> Freeze<T>(IEnumerable<T>? items) where T : class
        => Array.AsReadOnly(items is null ? [] : items.ToArray());

    /// <summary>Single-pass duplicate probe over the already materialized registration list.</summary>
    private static bool HasUniqueClassIds(IEnumerable<int> classIds)
    {
        var seen = new HashSet<int>();
        foreach (var classId in classIds)
        {
            if (!seen.Add(classId)) return false;
        }

        return true;
    }

    public string Id { get; }
    public string DisplayName { get; }

    /// <summary>
    /// Exact Unity version this plugin requires, or <see langword="null"/> when the archive's own
    /// version string (or a host-selected override) applies. The host must lock its version editor.
    /// </summary>
    public string? FixedUnityVersion { get; }

    public IReadOnlyList<IContainerHandler> Containers { get; }
    public ISerializedFilePolicy SerializedFilePolicy { get; }
    public AssetHints Hints { get; }
    public IAssetHintProvider? HintProvider { get; }
    public IReadOnlyList<IAssetExporter> Exporters { get; }
    public IReadOnlyList<ICatalogEnricher> CatalogEnrichers { get; }
    public IReadOnlyList<IAssetPreviewProvider> Previews { get; }
    public IReadOnlyList<IInlineAssetTextProvider> InlineTextProviders { get; }

    /// <summary>Logical type plugins. They are compile-time modules, not dynamically loaded DLLs.</summary>
    public IReadOnlyList<IAssetTypePlugin> TypePlugins { get; }
}
