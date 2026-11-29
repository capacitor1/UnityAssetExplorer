using System.Collections.Concurrent;
using System.Collections.Frozen;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.Container;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Plugins;
using UnityAssetExplorer.Core.Preview;

namespace UnityAssetExplorer.Core.Session;

/// <summary>
/// One serialized file inside the session, together with the container it came from.
/// </summary>
public sealed class AssetFile
{
    private readonly Func<string, IRandomAccessSource?> _externalResolver;
    private readonly ConcurrentDictionary<string, Lazy<IRandomAccessSource?>> _externalCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, AssetHints> _typeHints = [];
    private readonly ConcurrentDictionary<int, FrozenSet<string>> _typeFieldNames = [];
    private readonly IAssetHintProvider? _hintProvider;

    internal AssetFile(
        string displayPath,
        string sourcePath,
        string? containerPath,
        SerializedFileIndex index,
        IAssetContainer? bundle,
        Func<string, IRandomAccessSource?> externalResolver,
        AssetHints? hints = null,
        IReadOnlyList<IAssetExporter>? exporters = null,
        IAssetHintProvider? hintProvider = null,
        IReadOnlyList<IAssetPreviewProvider>? previews = null,
        AssetTypePluginRegistry? typePlugins = null,
        TextureDecodingOptions? textureDecoding = null,
        AssetLocator? locator = null)
    {
        DisplayPath = displayPath;
        SourcePath = sourcePath;
        SourceFileName = FileNameOf(sourcePath);
        ContainerPath = containerPath;
        Index = index;
        Bundle = bundle;
        Locator = locator;
        _externalResolver = externalResolver;
        Hints = hints ?? AssetHints.Empty;
        Exporters = exporters ?? [];
        _hintProvider = hintProvider;
        Previews = previews ?? [];
        TypePlugins = typePlugins;
        TextureDecoding = textureDecoding ?? new TextureDecodingOptions();
    }

    /// <summary>Path as the user opened it, or <c>container:node</c> for bundle nodes.</summary>
    public string DisplayPath { get; }

    /// <summary>The root input file this SerializedFile was expanded from.</summary>
    public string SourcePath { get; }

    /// <summary>Leaf name (with extension) of <see cref="SourcePath"/>; used by source grouping.</summary>
    public string SourceFileName { get; }

    /// <summary>Node path inside a bundle, or <see langword="null"/> for a loose file.</summary>
    public string? ContainerPath { get; }

    /// <summary>
    /// Physical source range and node identity used by map-backed selective loading. Null for
    /// directly constructed test files that never passed through the session loader.
    /// </summary>
    public AssetLocator? Locator { get; }

    public SerializedFileIndex Index { get; }

    public IAssetContainer? Bundle { get; }

    /// <summary>Explicit layout facts selected by the host, without exposing any game identity.</summary>
    public AssetHints Hints { get; }

    /// <summary>Session-scoped texture decoder choices; the default keeps the validated BCn path.</summary>
    public TextureDecodingOptions TextureDecoding { get; }

    /// <summary>File-scoped export extensions; Raw never calls them.</summary>
    public IReadOnlyList<IAssetExporter> Exporters { get; }
    /// <summary>Explicit file-scoped preview extensions for private resource layouts.</summary>
    public IReadOnlyList<IAssetPreviewProvider> Previews { get; }

    /// <summary>Session-selected type plugins; null for direct test construction.</summary>
    internal AssetTypePluginRegistry? TypePlugins { get; }

    internal bool HasTypePlugins => TypePlugins is { Plugins.Count: > 0 };

    internal AssetHints HintsFor(SerializedObjectInfo info)
    {
        if (_hintProvider is null || (uint)info.TypeId >= (uint)Index.Types.Count) return Hints;
        return _typeHints.GetOrAdd(info.TypeId, typeId => _hintProvider.GetHints(Index.Types[typeId], Hints));
    }

    /// <summary>
    /// Complete field-name set of one serialized type, cached per file and type. A missing
    /// TypeTree yields <see langword="null"/>.
    /// </summary>
    internal FrozenSet<string>? GetTypeFieldNames(SerializedObjectInfo info)
    {
        var types = Index.Types;
        if ((uint)info.TypeId >= (uint)types.Count || types[info.TypeId].Type is not { } type) return null;
        if (_typeFieldNames.TryGetValue(info.TypeId, out var cached)) return cached;
        // Build the whole set before publishing it: atlas sprites can ask the same type
        // concurrently and must never observe a half-built layout.
        var names = new HashSet<string>(type.Nodes.Count, StringComparer.Ordinal);
        foreach (var node in type.Nodes) names.Add(node.Name);
        return _typeFieldNames.GetOrAdd(info.TypeId, names.ToFrozenSet(StringComparer.Ordinal));
    }

    public string UnityVersion => Index.UnityVersion;

    public int TargetPlatform => Index.TargetPlatform;

    /// <summary>
    /// Resolves a streaming resource reference (<c>.resS</c>/<c>.resource</c>) to a source.
    /// Returns <see langword="null"/> when the resource is not available; the caller decides
    /// whether that is a warning or an error.
    /// </summary>
    public IRandomAccessSource? ResolveExternal(string pathName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathName);

        // Single flight: ConcurrentDictionary may run a value factory more than once under
        // contention and the resolver opens an owned source. Lazy guarantees the resolver itself
        // runs at most once per stored entry.
        var entry = _externalCache.GetOrAdd(pathName,
            static (key, resolver) => new Lazy<IRandomAccessSource?>(
                () => resolver(key), LazyThreadSafetyMode.ExecutionAndPublication),
            _externalResolver);
        IRandomAccessSource? source;
        try
        {
            source = entry.Value;
        }
        catch
        {
            // Lazy caches exceptions too; a failed attempt must stay retryable.
            _externalCache.TryRemove(new KeyValuePair<string, Lazy<IRandomAccessSource?>>(pathName, entry));
            throw;
        }
        if (source is null)
        {
            // A missing resource is not a permanent property of the path; drop the entry so a
            // later resolution can succeed once the file becomes available.
            _externalCache.TryRemove(new KeyValuePair<string, Lazy<IRandomAccessSource?>>(pathName, entry));
        }
        return source;
    }

    public override string ToString() => DisplayPath;

    private static string FileNameOf(string path)
    {
        var index = path.AsSpan().LastIndexOfAny('/', '\\');
        return index < 0 ? path : path[(index + 1)..];
    }
}
