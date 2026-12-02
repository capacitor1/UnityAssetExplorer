using UnityAssetExplorer.Core.Assets.Animation.AnimationClip;
using UnityAssetExplorer.Core.Assets.AudioClip;
using UnityAssetExplorer.Core.Assets.Common;
using UnityAssetExplorer.Core.Assets.Font;
using UnityAssetExplorer.Core.Assets.Material;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Assets.MonoScript;
using UnityAssetExplorer.Core.Assets.Shader;
using UnityAssetExplorer.Core.Assets.Sprite;
using UnityAssetExplorer.Core.Assets.TextAsset;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Assets.Texture3D;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Formats.TypeTree;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.Core.Preview;

/// <summary>UI-neutral preview dispatch. The caller owns worker scheduling and source/session lifetime.</summary>
public sealed class AssetPreviewSession
{
    private readonly AssetCatalog _catalog;
    private readonly ExportOptions _options;
    private readonly DiagnosticBag _diagnostics;
    private readonly IShaderProgramDisassembler? _disassembler;
    private readonly AssetExportContext? _sharedExports;
    private readonly TempCache? _sharedCache;
    private readonly Dictionary<int, IAssetPreviewProvider> _providers = [];
    public AssetPreviewSession(AssetCatalog catalog, ExportOptions options, DiagnosticBag diagnostics,
        IShaderProgramDisassembler? disassembler = null, AssetExportContext? sharedExports = null, TempCache? sharedCache = null)
    {
        _catalog = catalog;
        _options = options;
        _diagnostics = diagnostics;
        _disassembler = disassembler;
        _sharedExports = sharedExports;
        _sharedCache = sharedCache;
        IAssetPreviewProvider[] providers = [new Texture2DPreview(), new Texture3DPreview(), new SpritePreview(), new TextAssetPreview(),
            new ShaderPreview(), new FontPreview(), new MaterialPreview(), new MonoBehaviourPreview(),
            new MonoScriptPreview(),
            new AnimationClipPreview(_options.AclDecoder), new AudioClipPreview(),
            new Assets.Mesh.MeshPreview(), new Assets.Animation.Animator.AnimatorPreview(),
            new Assets.VideoClip.VideoClipPreview()];
        foreach (var provider in providers) _providers.Add(provider.ClassId, provider);
    }
    public AssetPreview Create(AssetEntry entry, bool dump = false, IProgress<PreviewProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();
        var cache = _sharedCache ?? new TempCache(_options.Cache);
        AssetPreviewContext? context = null;
        try
        {
            context = new(_catalog, cache, _options with { OutputDirectory = cache.SessionDirectory },
                _diagnostics, _disassembler, cancellationToken, _sharedExports, progress);
            // An explicit plugin preview wins over the built-in type preview.
            var provider = entry.File.Previews.FirstOrDefault(value => value.ClassId == entry.ClassId) ??
                _providers.GetValueOrDefault(entry.ClassId);
            var note = entry.ClassId switch
            {
                (int)Formats.SerializedFile.ClassId.GameObject =>
                    "3D preview is available from the owning Animator; this GameObject itself exports as GLB.",
                (int)Formats.SerializedFile.ClassId.SkinnedMeshRenderer =>
                    "3D preview is available from the owning Animator; this component exports as serialized data.",
                _ => "Use Export/Raw (or a Dump request) to retrieve the serialized payload.",
            };
            var preview = dump ? context.Dump(entry) :
                provider?.Create(context, entry) ?? context.Metadata(entry, note);
            if (cancellationToken.IsCancellationRequested) { preview.Dispose(); cancellationToken.ThrowIfCancellationRequested(); }
            preview.Own(cache, context, _sharedCache is null);
            return preview;
        }
        catch (OperationCanceledException) { context?.Dispose(); if (_sharedCache is null) cache.Dispose(); throw; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or
            UnauthorizedAccessException or ArgumentException or OverflowException or FormatException or
            TypeTreeLayoutMismatchException or OutOfMemoryException or InvalidOperationException)
        {
            context?.Dispose();
            if (_sharedCache is null) cache.Dispose();
            var diagnostic = new Diagnostic(DiagnosticSeverity.Error, $"Preview preparation failed: {ex.Message}", entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex);
            _diagnostics.Add(diagnostic);
            return AssetPreview.Failed(diagnostic);
        }
        catch (EmptyAssetException ex)
        {
            context?.Dispose();
            if (_sharedCache is null) cache.Dispose();
            // An external reference (an installed system font, for example) is not a defect: show it
            // as information instead of a red error, and keep the same failed-preview shape.
            var severity = ex.IsExternalReference ? DiagnosticSeverity.Info : DiagnosticSeverity.Error;
            var diagnostic = new Diagnostic(severity, ex.Message, entry.File.DisplayPath, entry.Info.DataOffset, entry.PathId, ex);
            _diagnostics.Add(diagnostic);
            return AssetPreview.Failed(diagnostic);
        }
        catch { context?.Dispose(); if (_sharedCache is null) cache.Dispose(); throw; }
    }

    /// <summary>Streams a class layout for the Asset Classes view; it never materializes object bodies.</summary>
    public AssetPreview CreateType(AssetFile file, Formats.SerializedFile.SerializedType type,
        IProgress<PreviewProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var cache = _sharedCache ?? new TempCache(_options.Cache);
        AssetPreviewContext? context = null;
        try
        {
            context = new(_catalog, cache, _options with { OutputDirectory = cache.SessionDirectory },
                _diagnostics, _disassembler, cancellationToken, _sharedExports, progress);
            var preview = context.Text(writer =>
            {
                writer.WriteLine($"Class {type.ClassId}, raw class {type.RawClassId}");
                writer.WriteLine("File: " + file.DisplayPath);
                writer.WriteLine("Unity: " + file.UnityVersion);
                if (type.Type is null) writer.WriteLine("No TypeTree is present for this type.");
                else
                {
                    foreach (var node in type.Type.Nodes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (node.Level < 0) throw new InvalidDataException("TypeTree level is negative.");
                        var spaces = (long)node.Level * 2;
                        while (spaces > 0)
                        {
                            var count = (int)Math.Min(64, spaces);
                            writer.Write("                                                                ".AsSpan(0, count));
                            spaces -= count;
                        }
                        writer.WriteLine($"{node.Type} {node.Name}  size={node.ByteSize}  flags=0x{node.MetaFlag:X}");
                    }
                }
            }, "TypeTree layout");
            preview.Own(cache, context, _sharedCache is null);
            return preview;
        }
        catch { context?.Dispose(); if (_sharedCache is null) cache.Dispose(); throw; }
    }
}
