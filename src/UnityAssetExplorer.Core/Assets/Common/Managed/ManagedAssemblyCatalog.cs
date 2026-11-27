using System.Reflection;
using System.Runtime.InteropServices;
using ICSharpCode.Decompiler;
using UnityAssetExplorer.Core.Diagnostics;

namespace UnityAssetExplorer.Core.Assets.Common.Managed;

/// <summary>
/// Read-only view over a game's <c>Managed</c> folder. Assemblies are inspected with
/// <see cref="MetadataLoadContext"/> for type/field metadata, and decompiled with ILSpy only when
/// a MonoScript asks for source. No code is executed, no game runtime is initialized, and the
/// files are never written to.
/// </summary>
public sealed class ManagedAssemblyCatalog : IDisposable
{
    private readonly MetadataLoadContext _context;
    private readonly Dictionary<string, Assembly> _assemblies;
    private readonly Dictionary<string, string> _paths;
    private readonly Lock _gate = new();
    private readonly Lock _decompilerGate = new();
    private readonly Dictionary<string, ManagedSourceResult> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Lazy<ManagedSourceResult>> _inflight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ManagedAssemblyDecompiler?> _decompilers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _decompilerErrors = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _disposed;

    private ManagedAssemblyCatalog(MetadataLoadContext context, Dictionary<string, Assembly> assemblies,
        Dictionary<string, string> paths, string directory)
    {
        _context = context;
        _assemblies = assemblies;
        _paths = paths;
        AssemblyDirectory = directory;
    }

    public int AssemblyCount => _assemblies.Count;

    /// <summary>The resolved folder the catalog was opened from; useful for diagnostics.</summary>
    public string AssemblyDirectory { get; }

    /// <summary>Opens an explicitly selected <c>Managed</c> folder; no folder is discovered here.</summary>
    public static ManagedAssemblyCatalog? TryOpen(string? directory, DiagnosticBag? diagnostics = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        MetadataLoadContext? context = null;
        try
        {
            directory = Path.GetFullPath(directory);
            // A game's Managed folder ships its own mscorlib/System.* files. MetadataLoadContext
            // rejects two files with the same assembly name, so keep the game copy and only fill
            // gaps from the running runtime.
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var gameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // PE header probing is I/O bound; parallelize the folder scan and merge deterministically.
            var files = Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly).ToArray();
            var resolved = new (string? Name, string Path)[files.Length];
            Parallel.For(0, files.Length, new ParallelOptions { CancellationToken = cancellationToken },
                i => resolved[i] = (TryGetAssemblyName(files[i]), files[i]));
            foreach (var (name, path) in resolved)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (name is not null)
                {
                    paths[name] = path;
                    gameNames.Add(name);
                }
            }

            if (gameNames.Count == 0) return null; // Do not scan runtime assemblies for a missing game catalog.

            var runtimeFiles = Directory.EnumerateFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll").ToArray();
            var runtimeResolved = new (string? Name, string Path)[runtimeFiles.Length];
            Parallel.For(0, runtimeFiles.Length, new ParallelOptions { CancellationToken = cancellationToken },
                i => runtimeResolved[i] = (TryGetAssemblyName(runtimeFiles[i]), runtimeFiles[i]));
            foreach (var (name, path) in runtimeResolved)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (name is not null && !paths.ContainsKey(name))
                {
                    paths[name] = path;
                }
            }

            context = new MetadataLoadContext(new PathAssemblyResolver(paths.Values));
            var assemblies = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, path) in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!gameNames.Contains(name))
                {
                    continue;
                }

                try
                {
                    assemblies[name] = context.LoadFromAssemblyPath(Path.GetFullPath(path));
                }
                catch (Exception ex) when (IsMetadataFailure(ex))
                {
                    diagnostics?.Warning(
                        $"Managed assembly '{Path.GetFileName(path)}' could not be read: {ex.Message}",
                        path);
                }
            }

            if (assemblies.Count == 0) return null;
            var catalog = new ManagedAssemblyCatalog(context, assemblies, paths, Path.GetFullPath(directory));
            context = null; // Ownership transfers only on success; all other paths dispose below.
            return catalog;
        }
        catch (Exception ex) when (IsMetadataFailure(ex))
        {
            diagnostics?.Warning(
                $"Managed assembly folder '{directory}' could not be opened: {ex.Message}",
                directory);
            return null;
        }
        finally
        {
            context?.Dispose();
        }
    }

    private static string? TryGetAssemblyName(string path)
    {
        try
        {
            return AssemblyName.GetAssemblyName(path).Name;
        }
        catch (Exception ex) when (IsMetadataFailure(ex))
        {
            // Native or otherwise non-managed DLLs in the folder are simply ignored.
            return null;
        }
    }

    /// <summary>Exposes the metadata type for diagnostics and layout building; no code is executed.</summary>
    public Type? FindType(string assemblyName, string fullName)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        ArgumentNullException.ThrowIfNull(fullName);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return FindTypeCore(assemblyName, fullName);
        }
    }

    /// <summary>Finds the game assembly file for a MonoScript's assembly name.</summary>
    public string? FindAssemblyPath(string assemblyName)
    {
        ArgumentNullException.ThrowIfNull(assemblyName);
        var name = NormalizeAssemblyName(assemblyName);
        if (name.Length == 0) return null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _paths.GetValueOrDefault(name);
        }
    }

    /// <summary>
    /// Decompiles one managed type from a game assembly. The result is reconstructed C#, not the
    /// original source file; no code is executed. Cancellation is checked before/after the ILSpy
    /// call because the decompiler itself has no cancellable overload.
    /// </summary>
    public ManagedSourceResult DecompileType(string assemblyName, string fullName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedAssembly = NormalizeAssemblyName(assemblyName);
        var key = $"{normalizedAssembly}\0{fullName}";
        Lazy<ManagedSourceResult> pending;
        lock (_decompilerGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sources.TryGetValue(key, out var cached)) return cached;
            // One decompile per key, even when several workers ask for the same MonoScript at once.
            if (!_inflight.TryGetValue(key, out pending!))
            {
                pending = new Lazy<ManagedSourceResult>(
                    () => DecompileCached(normalizedAssembly, fullName, key), LazyThreadSafetyMode.ExecutionAndPublication);
                _inflight.Add(key, pending);
            }
        }

        try
        {
            return pending.Value;
        }
        finally
        {
            lock (_decompilerGate)
            {
                _inflight.Remove(key);
            }
        }
    }

    private ManagedSourceResult DecompileCached(string normalizedAssembly, string fullName, string key)
    {
        ManagedSourceResult result;
        try
        {
            result = DecompileTypeCore(normalizedAssembly, fullName, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is DecompilerException || IsMetadataFailure(ex))
        {
            result = ManagedSourceResult.Unavailable(
                $"Decompiling '{fullName}' from '{normalizedAssembly}' failed: {ex.Message}");
        }

        lock (_decompilerGate)
        {
            if (!_disposed) _sources[key] = result;
        }

        return result;
    }

    private ManagedSourceResult DecompileTypeCore(string assemblyName, string fullName,
        CancellationToken cancellationToken)
    {
        ManagedAssemblyDecompiler? host;
        string? openError;
        lock (_decompilerGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_decompilers.TryGetValue(assemblyName, out host))
            {
                var path = _paths.GetValueOrDefault(assemblyName);
                if (path is null)
                {
                    _decompilers.Add(assemblyName, null);
                    _decompilerErrors.Add(assemblyName,
                        $"Assembly '{assemblyName}' is not in the selected Managed folder. " +
                        "Set the Managed assembly folder in Options to decompile MonoScript source.");
                }
                else
                {
                    try
                    {
                        host = ManagedAssemblyDecompiler.Open(path);
                        _decompilers.Add(assemblyName, host);
                        _decompilerErrors.Add(assemblyName, null);
                    }
                    catch (Exception ex) when (ex is DecompilerException || IsMetadataFailure(ex))
                    {
                        _decompilers.Add(assemblyName, null);
                        _decompilerErrors.Add(assemblyName,
                            $"Opening managed assembly '{Path.GetFileName(path)}' for decompilation failed: {ex.Message}");
                    }
                }
            }

            openError = _decompilerErrors.GetValueOrDefault(assemblyName);
        }

        if (host is null)
        {
            return ManagedSourceResult.Unavailable(openError ??
                $"Managed assembly '{assemblyName}' could not be opened for decompilation.");
        }

        return host.Decompile(fullName, cancellationToken);
    }

    private static string NormalizeAssemblyName(string assemblyName)
    {
        var name = Path.GetFileName(assemblyName.Trim());
        // Dots are legal in an assembly's simple name. Strip only a real binary suffix, not
        // the last namespace segment (e.g. Unity.TextMeshPro -> Unity).
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name;
    }

    private Type? FindTypeCore(string assemblyName, string fullName)
    {
        assemblyName = NormalizeAssemblyName(assemblyName);
        if (_assemblies.TryGetValue(assemblyName, out var assembly))
        {
            var type = assembly.GetType(fullName, throwOnError: false);
            if (type is not null)
            {
                return type;
            }
        }

        // Only the documented legacy UnityEngine -> module split may cross assembly identity.
        // Searching arbitrary assemblies could turn a missing assembly into plausible wrong JSON.
        if (!string.Equals(assemblyName, "UnityEngine", StringComparison.OrdinalIgnoreCase)) return null;
        Type? found = null;
        foreach (var candidate in _assemblies.Values)
        {
            if (candidate.GetName().Name?.StartsWith("UnityEngine.", StringComparison.Ordinal) != true) continue;
            var type = candidate.GetType(fullName, throwOnError: false);
            if (type is not null)
            {
                if (found is not null) throw new TypeLoadException($"Unity module type '{fullName}' is ambiguous.");
                found = type;
            }
        }

        return found;
    }

    private static bool IsMetadataFailure(Exception ex)
        => ex is IOException or UnauthorizedAccessException or BadImageFormatException or
            ArgumentException or InvalidOperationException or TypeLoadException or ReflectionTypeLoadException;

    public void Dispose()
    {
        List<ManagedAssemblyDecompiler> decompilers = [];
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _context.Dispose();
            _assemblies.Clear();
            _paths.Clear();
            lock (_decompilerGate)
            {
                foreach (var decompiler in _decompilers.Values)
                {
                    if (decompiler is not null) decompilers.Add(decompiler);
                }
                _decompilers.Clear();
                _decompilerErrors.Clear();
                _sources.Clear();
                _inflight.Clear();
            }
        }

        foreach (var decompiler in decompilers) decompiler.Dispose();
    }
}
