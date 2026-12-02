using UnityAssetExplorer.App.Settings;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO.Cache;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;
using UnityAssetExplorer.Native.Assets.Animation.Acl;
using UnityAssetExplorer.Native.Assets.Shader;

namespace UnityAssetExplorer.App.Preview;

/// <summary>Thin host adapter owning the shared preview/native backend. View controls choose their read windows.</summary>
internal sealed class PreviewService : IDisposable
{
    private readonly AssetCatalog _catalog;
    private readonly AssetSession _session;
    private readonly D3DCompilerDisassembler _disassembler = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<IDisposable> _retiredShared = [];
    private TempCache? _sharedCache;
    private AssetExportContext? _sharedExports;
    private AnimeStudioAclDecoder? _aclDecoder;
    private ExportLayout? _sharedLayout;
    private string? _sharedAssemblyDirectory;
    private CacheOptions? _sharedCacheOptions;

    public PreviewService(AssetSession session, AssetCatalog catalog)
    {
        _session = session;
        _catalog = catalog;
    }

    public PreviewContent Create(AssetEntry entry, AppSettings settings, bool dump,
        CancellationToken cancellationToken, IProgress<PreviewProgress>? progress = null)
    {
        // Host calls this from tracked workers; canceled waiters cannot block the current request.
        _gate.Wait(cancellationToken);
        try
        {
            EnsureShared(settings);
            var options = new ExportOptions
            {
                OutputDirectory = _sharedCache!.SessionDirectory,
                Layout = settings.Layout,
                AssemblyDirectory = string.IsNullOrWhiteSpace(settings.AssemblyDirectory)
                    ? null
                    : settings.AssemblyDirectory,
                Cache = settings.Cache,
                AclDecoder = _aclDecoder,
            };
            var previewSession = new AssetPreviewSession(_catalog, options, _session.Diagnostics,
                _disassembler, _sharedExports, _sharedCache);
            var preview = previewSession.Create(entry, dump, progress, cancellationToken);
            try
            {
                return Convert(preview, cancellationToken);
            }
            catch
            {
                preview.Dispose();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EnsureShared(AppSettings settings)
    {
        if (_sharedExports is not null && _sharedLayout == settings.Layout &&
            string.Equals(_sharedAssemblyDirectory, settings.AssemblyDirectory, StringComparison.OrdinalIgnoreCase) &&
            _sharedCacheOptions == settings.Cache)
        {
            return;
        }

        // An already displayed preview still holds documents that read from the current cache on
        // demand, so replacing the settings must retire (not dispose) the old set. Everything
        // retired here is released with this service, i.e. after the previews have been detached.
        RetireShared();
        _sharedCache = new TempCache(settings.Cache);
        _aclDecoder = new AnimeStudioAclDecoder(settings.Cache);
        var options = new ExportOptions
        {
            OutputDirectory = _sharedCache.SessionDirectory,
            Layout = settings.Layout,
            AssemblyDirectory = string.IsNullOrWhiteSpace(settings.AssemblyDirectory)
                ? null
                : settings.AssemblyDirectory,
            Cache = settings.Cache,
            AclDecoder = _aclDecoder,
        };
        _sharedExports = new AssetExportContext(_catalog, options,
            new ExportFileWriter(options.OutputDirectory), _session.Diagnostics, _sharedCache);
        _sharedLayout = settings.Layout;
        _sharedAssemblyDirectory = settings.AssemblyDirectory;
        _sharedCacheOptions = settings.Cache;
    }

    /// <summary>Moves the shared backend to a retirement list; disposal order is dependency-safe.</summary>
    private void RetireShared()
    {
        if (_sharedCache is not null) _retiredShared.Add(_sharedCache);
        if (_sharedExports is not null) _retiredShared.Add(_sharedExports);
        if (_aclDecoder is not null) _retiredShared.Add(_aclDecoder);
        _sharedCache = null;
        _sharedExports = null;
        _aclDecoder = null;
        _sharedLayout = null;
        _sharedAssemblyDirectory = null;
        _sharedCacheOptions = null;
    }

    private static PreviewContent Convert(AssetPreview preview, CancellationToken cancellationToken)
    {
        var information = preview.Information;
        switch (preview.Kind)
        {
            case AssetPreviewKind.Image:
            {
                var source = preview.ImageSource ?? throw new InvalidDataException(AppI18n.T("app.preview.missingImage"));
                cancellationToken.ThrowIfCancellationRequested();
                return PreviewContent.ImageContent(source, information, preview);
            }

            case AssetPreviewKind.Font:
            {
                var data = preview.Font ?? throw new InvalidDataException(AppI18n.T("app.preview.missingFont"));
                var name = preview.FontName ?? AppI18n.T("app.font.title");
                // The preview keeps the font slice alive; the view copies it before content disposal.
                return PreviewContent.FontContent(data, name, information, preview);
            }

            case AssetPreviewKind.Audio:
            {
                var audio = preview.Audio ?? throw new InvalidDataException(AppI18n.T("app.preview.missingAudio"));
                return PreviewContent.AudioContent(audio, information, preview);
            }

            case AssetPreviewKind.Video:
            {
                var video = preview.Video ?? throw new InvalidDataException(AppI18n.T("app.preview.missingVideo"));
                return PreviewContent.VideoContent(video, information, preview);
            }

            case AssetPreviewKind.Model:
            {
                var model = preview.Model ?? throw new InvalidDataException(AppI18n.T("app.preview.missingModel"));
                return PreviewContent.ModelContent(model, information, preview);
            }

            case AssetPreviewKind.Failure:
            {
                var message = preview.Failure?.ToString() ?? AppI18n.T("app.preview.failed");
                preview.Dispose();
                return PreviewContent.FailureContent(message);
            }

            default:
            {
                var ownsDocument = preview.Document is null;
                var document = preview.Document ??
                    PreviewTextDocument.FromString(AppI18n.T("app.preview.noDocument"));
                return PreviewContent.TextContent(document, information, preview, ownsDocument);
            }
        }
    }

    public void Dispose()
    {
        _disassembler.Dispose();
        // Reverse creation order: decoders and export contexts before the cache they depend on.
        for (var i = _retiredShared.Count - 1; i >= 0; i--) _retiredShared[i].Dispose();
        _retiredShared.Clear();
        _aclDecoder?.Dispose();
        _sharedExports?.Dispose();
        _sharedCache?.Dispose();
        _aclDecoder = null;
        _sharedExports = null;
        _sharedCache = null;
        _gate.Dispose();
    }

    public PreviewContent CreateType(AssetFile file, Core.Formats.SerializedFile.SerializedType type,
        AppSettings settings, CancellationToken cancellationToken, IProgress<PreviewProgress>? progress = null)
    {
        _gate.Wait(cancellationToken);
        try
        {
            EnsureShared(settings);
            var options = new ExportOptions { OutputDirectory = _sharedCache!.SessionDirectory, Cache = settings.Cache };
            var preview = new AssetPreviewSession(_catalog, options, _session.Diagnostics, _disassembler, _sharedExports, _sharedCache)
                .CreateType(file, type, progress, cancellationToken);
            return Convert(preview, cancellationToken);
        }
        finally { _gate.Release(); }
    }
}
