using System.Reflection;
using UnityAssetExplorer.Core.Assets.Common.Managed;
using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Formats.TypeTree;

namespace UnityAssetExplorer.Core.Assets.MonoBehaviour;

/// <summary>
/// Builds and caches MonoBehaviour serialized layouts from a shared managed-assembly catalog.
/// This stays in the MonoBehaviour slice because the layout rules are MonoBehaviour-specific;
/// the catalog itself is shared with MonoScript source decompilation.
/// </summary>
public sealed class ManagedLayoutResolver
{
    private readonly ManagedAssemblyCatalog _catalog;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ManagedLayoutResult> _layouts = new(StringComparer.Ordinal);

    public ManagedLayoutResolver(ManagedAssemblyCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _catalog = catalog;
    }

    /// <summary>Public entry point for hosts and diagnostics tools.</summary>
    public TypeTree? TryBuildLayout(MonoScriptInfo script, string unityVersion, uint fileVersion, out string? error)
        => TryBuildLayout(script, Common.UnityVersion.Parse(unityVersion), fileVersion, out error);

    /// <summary>Builds a MonoBehaviour layout, or returns null with a reason when it cannot be exact.</summary>
    internal TypeTree? TryBuildLayout(MonoScriptInfo script, Common.UnityVersion version, uint fileVersion,
        out string? error)
    {
        var result = ResolveLayout(script, version, fileVersion);
        error = result.Error;
        return result.Layout;
    }

    /// <summary>Returns an exact layout or a stable diagnostic reason; never executes script code.</summary>
    public ManagedLayoutResult ResolveLayout(MonoScriptInfo script, string unityVersion, uint fileVersion,
        int targetPlatform = 19, CancellationToken cancellationToken = default)
        => ResolveLayout(script, Common.UnityVersion.Parse(unityVersion), fileVersion, targetPlatform, cancellationToken);

    internal ManagedLayoutResult ResolveLayout(MonoScriptInfo script, Common.UnityVersion version, uint fileVersion,
        int targetPlatform = 19, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        cancellationToken.ThrowIfCancellationRequested();
        var key = $"{script.AssemblyName}\0{script.FullName}\0{version}\0{fileVersion}\0{targetPlatform}";
        lock (_gate)
        {
            if (_layouts.TryGetValue(key, out var cached)) return cached;

            ManagedLayoutResult result;
            try
            {
                var type = _catalog.FindType(script.AssemblyName, script.FullName);
                if (type is null)
                {
                    result = ManagedLayoutResult.Unavailable(
                        $"Type '{script.FullName}' was not found in assembly '{script.AssemblyName}' (missing, unreadable, or mismatched assembly).");
                }
                else
                {
                    var layout = new UnityLayoutBuilder(version, fileVersion, targetPlatform, cancellationToken).Build(type);
                    result = new(layout, null);
                }
            }
            catch (NotSupportedException ex)
            {
                result = ManagedLayoutResult.Unsupported(ex.Message);
            }
            catch (Exception ex) when (IsMetadataFailure(ex))
            {
                result = ManagedLayoutResult.Unavailable(
                    $"Reading '{script.FullName}' in '{script.AssemblyName}' failed: {ex.Message}");
            }

            _layouts.Add(key, result);
            return result;
        }
    }

    private static bool IsMetadataFailure(Exception ex)
        => ex is IOException or UnauthorizedAccessException or BadImageFormatException or
            ArgumentException or InvalidOperationException or TypeLoadException or ReflectionTypeLoadException;
}
