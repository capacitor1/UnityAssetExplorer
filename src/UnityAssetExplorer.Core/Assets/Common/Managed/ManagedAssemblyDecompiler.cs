using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace UnityAssetExplorer.Core.Assets.Common.Managed;

/// <summary>
/// One read-only PEFile/CSharpDecompiler pair, reused for every MonoScript in the same assembly.
/// It is only used for display/export; no IL is executed. ILSpy's decompiler is not documented as
/// thread-safe, so calls against one host are serialized.
/// </summary>
internal sealed class ManagedAssemblyDecompiler : IDisposable
{
    private readonly FileStream _stream;
    private readonly PEFile _file;
    private readonly CSharpDecompiler _decompiler;
    private readonly Lock _gate = new();
    private bool _disposed;

    private ManagedAssemblyDecompiler(FileStream stream, PEFile file, CSharpDecompiler decompiler)
    {
        _stream = stream;
        _file = file;
        _decompiler = decompiler;
    }

    public static ManagedAssemblyDecompiler Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        PEFile? file = null;
        try
        {
            file = new PEFile(path, stream, PEStreamOptions.PrefetchEntireImage);
            var resolver = new UniversalAssemblyResolver(path, throwOnError: false, file.DetectTargetFrameworkId());
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) resolver.AddSearchDirectory(directory);
            var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
            if (Directory.Exists(runtimeDirectory)) resolver.AddSearchDirectory(runtimeDirectory);

            var decompiler = new CSharpDecompiler(file, resolver, new DecompilerSettings
            {
                ThrowOnAssemblyResolveErrors = false,
            });
            return new ManagedAssemblyDecompiler(stream, file, decompiler);
        }
        catch
        {
            file?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    public ManagedSourceResult Decompile(string fullName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullName);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var definition = FindDefinition(fullName);
            if (definition is null)
            {
                return ManagedSourceResult.Unavailable(
                    $"Type '{fullName}' was not found in '{Path.GetFileName(_file.FileName)}'.");
            }

            // IL2CPP players sometimes ship metadata-only reference assemblies. They are valid
            // managed PEs but contain no IL, so decompiling them would invent empty method bodies.
            if (definition.Kind == TypeKind.Class && HasMethodsWithoutBodies(definition))
            {
                return ManagedSourceResult.Unavailable(
                    $"Type '{fullName}' has no IL method bodies in '{Path.GetFileName(_file.FileName)}' " +
                    "(metadata-only/IL2CPP assembly). Only standard managed assemblies with IL are supported.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var source = _decompiler.DecompileTypeAsString(definition.FullTypeName);
            cancellationToken.ThrowIfCancellationRequested();
            return new(source, null);
        }
    }

    private ITypeDefinition? FindDefinition(string fullName)
    {
        // Fast path: a top-level type resolves through the module's name index instead of a full scan.
        if (!fullName.Contains('+'))
        {
            try
            {
                var direct = _decompiler.TypeSystem.MainModule.GetTypeDefinition(new TopLevelTypeName(fullName));
                if (direct is not null && string.Equals(direct.FullName, fullName, StringComparison.Ordinal))
                    return direct;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                // Fall through to the ordered scan for non-standard names.
            }
        }

        ITypeDefinition? normalizedMatch = null;
        var hasPlus = fullName.Contains('+');
        // Normalize the requested name once instead of allocating it for every candidate type.
        var normalizedTarget = hasPlus ? fullName.Replace('+', '.') : fullName;
        foreach (var type in _decompiler.TypeSystem.MainModule.TypeDefinitions)
        {
            if (string.Equals(type.FullName, fullName, StringComparison.Ordinal) ||
                string.Equals(type.ReflectionName, fullName, StringComparison.Ordinal))
            {
                return type;
            }

            // Unity may store nested classes with '+' while ILSpy's FullName uses '.'.
            if (normalizedMatch is null)
            {
                var candidate = type.FullName.Contains('+') ? type.FullName.Replace('+', '.') : type.FullName;
                if (string.Equals(candidate, normalizedTarget, StringComparison.Ordinal))
                    normalizedMatch = type;
            }
        }

        return normalizedMatch;
    }

    private static bool HasMethodsWithoutBodies(ITypeDefinition definition)
    {
        var any = false;
        foreach (var method in definition.Methods)
        {
            any = true;
            if (method.HasBody) return false;
        }

        return any;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _file.Dispose();
            _stream.Dispose();
        }
    }
}
