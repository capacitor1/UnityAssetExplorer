using UnityAssetExplorer.App.Preview;
using UnityAssetExplorer.Core.Assets.MonoBehaviour;
using UnityAssetExplorer.Core.Preview;
using UnityAssetExplorer.Core.Session;

namespace UnityAssetExplorer.App;

public sealed partial class MainForm
{
    private PreviewContent? _currentPreview;
    private PreviewContent? _currentDump;

    private async void ShowPreview(AssetEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_closing || IsDisposed) return;
        var catalog = _catalog;
        var dump = _rightTabs.SelectedTab == _dumpPage;
        if (!_previewEnabled && !dump)
        {
            ShowPreviewMessage(AppI18n.T("app.preview.disabled"), AssetDescription.ShortLabel(entry));
            return;
        }

        var service = _previewService;
        if (service is null)
        {
            ShowPreviewMessage(AppI18n.T("app.preview.openPrompt"));
            return;
        }

        await EnsureManagedAssemblyDirectoryAsync([entry]);
        if (_closing || IsDisposed || !ReferenceEquals(_catalog, catalog) ||
            !ReferenceEquals(_previewService, service)) return;
        CancelPreview();
        _previewCts = new CancellationTokenSource();
        var token = _previewCts.Token;
        var generation = ++_previewGeneration;
        if (dump)
        {
            ShowDumpMessage(AppI18n.T("app.preview.loadingDump"));
            TrackPresentation(LoadPreviewAsync(service, entry, dump, generation, token, null));
            return;
        }

        ShowPreviewMessage(AppI18n.T("app.preview.loading"), AssetDescription.ShortLabel(entry));
        _previewProgressBar.Value = 0;
        _previewProgressLabel.Text = AppI18n.T("app.preview.preparing");
        _previewProgressPanel.Visible = true;
        var progress = new Progress<PreviewProgress>(value =>
        {
            if (IsDisposed || _closing || generation != _previewGeneration) return;
            _previewProgressLabel.Text = value.Stage;
            _previewProgressBar.Value = Math.Clamp((int)Math.Round(value.Fraction * 1000), 0, 1000);
        });
        TrackPresentation(LoadPreviewAsync(service, entry, dump, generation, token, progress));
    }

    private async Task LoadPreviewAsync(PreviewService service, AssetEntry entry, bool dump, int generation,
        CancellationToken cancellationToken, IProgress<PreviewProgress>? progress)
    {
        try
        {
            var settings = _settings.Snapshot();
            var content = await _previewWork.Run(
                token => service.Create(entry, settings, dump, token, progress),
                cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested || generation != _previewGeneration || _closing || IsDisposed)
            {
                content.Dispose();
                return;
            }

            if (dump) ApplyDump(content); else ApplyPreview(content);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            if (generation == _previewGeneration && !_closing && !IsDisposed)
            {
                if (dump) ShowDumpMessage(ex.Message); else ShowPreviewMessage(ex.Message, AssetDescription.ShortLabel(entry));
            }
        }
        finally
        {
            if (!IsDisposed && generation == _previewGeneration)
            {
                _previewProgressPanel.Visible = false;
                _previewCts?.Dispose();
                _previewCts = null;
            }
        }
    }

    private void ApplyPreview(PreviewContent content)
    {
        var applied = false;
        try
        {
            switch (content.Kind)
            {
                case PreviewKind.Image:
                {
                    var source = content.ImageSource;
                    if (source is null)
                    {
                        ShowPreviewMessage(AppI18n.T("app.preview.noImage"));
                        return;
                    }

                    _textViewer.Clear();
                    _fontView.Clear();
                    ClearInteractiveViewers();
                    if (content.VolumeSource is { } volume)
                    {
                        // A volume shows one depth slice plus a slice slider instead of a filmstrip.
                        _imageViewer.SetSource(null);
                        _volumeViewer.SetVolume(volume, _displayAssetInfo ? content.Info : null);
                        _previewMessage.Visible = false;
                        _imageViewer.Visible = false;
                        _textViewer.Visible = false;
                        _fontView.Visible = false;
                        _volumeViewer.Visible = true;
                        break;
                    }

                    _volumeViewer.Clear();
                    _imageViewer.SetSource(source);
                    _previewMessage.Visible = false;
                    _textViewer.Visible = false;
                    _fontView.Visible = false;
                    _volumeViewer.Visible = false;
                    _imageViewer.Visible = true;
                    break;
                }

                case PreviewKind.Text:
                {
                    _imageViewer.SetSource(null);
                    _fontView.Clear();
                    ClearInteractiveViewers();
                    _textViewer.SetDocument(content.Document);
                    _previewMessage.Visible = false;
                    _imageViewer.Visible = false;
                    _fontView.Visible = false;
                    _textViewer.Visible = true;
                    break;
                }

                case PreviewKind.Font:
                {
                    _imageViewer.SetSource(null);
                    _textViewer.Clear();
                    ClearInteractiveViewers();
                    if (content.Font is not null)
                    {
                        _fontView.SetFont(content.Font);
                        _fontView.InfoText = content.Info;
                    }

                    _previewMessage.Visible = false;
                    _imageViewer.Visible = false;
                    _textViewer.Visible = false;
                    _fontView.Visible = true;
                    break;
                }

                case PreviewKind.Audio:
                {
                    if (content.Audio is null) { ShowPreviewMessage(AppI18n.T("app.preview.noAudio")); return; }
                    _imageViewer.SetSource(null); _textViewer.Clear(); _fontView.Clear();
                    _modelViewer.Clear(); _videoViewer.Clear();
                    _audioViewer.SetAudio(content.Audio, _displayAssetInfo ? content.Info : null);
                    _previewMessage.Visible = false;
                    _imageViewer.Visible = false; _textViewer.Visible = false; _fontView.Visible = false;
                    _modelViewer.Visible = false; _videoViewer.Visible = false;
                    _audioViewer.Visible = true;
                    break;
                }

                case PreviewKind.Video:
                {
                    if (content.Video is null) { ShowPreviewMessage(AppI18n.T("app.preview.noVideo")); return; }
                    _imageViewer.SetSource(null); _textViewer.Clear(); _fontView.Clear();
                    _modelViewer.Clear(); _audioViewer.Clear();
                    _videoViewer.Visible = true;
                    _videoViewer.SetVideo(content.Video);
                    _previewMessage.Visible = false;
                    _imageViewer.Visible = false; _textViewer.Visible = false; _fontView.Visible = false;
                    _modelViewer.Visible = false; _audioViewer.Visible = false;
                    break;
                }

                case PreviewKind.Model:
                {
                    if (content.Model is null) { ShowPreviewMessage(AppI18n.T("app.preview.noModel")); return; }
                    _imageViewer.SetSource(null); _textViewer.Clear(); _fontView.Clear();
                    _audioViewer.Clear(); _videoViewer.Clear();
                    _modelViewer.SetScene(content.Model);
                    _previewMessage.Visible = false;
                    _imageViewer.Visible = false; _textViewer.Visible = false; _fontView.Visible = false;
                    _audioViewer.Visible = false; _videoViewer.Visible = false;
                    _modelViewer.Visible = true;
                    break;
                }

                case PreviewKind.Failure:
                    ShowPreviewMessage(content.FailureMessage ?? AppI18n.T("app.preview.failed"));
                    break;
            }

            SetPreviewInfo(content.Info);
            applied = true;
        }
        finally
        {
            if (applied)
            {
                var previous = _currentPreview;
                _currentPreview = content;
                if (previous is not null) RetireContent(previous);
            }
            else
            {
                content.Dispose();
            }
        }
    }

    private void ShowPreviewMessage(string message, string? info = null)
    {
        ClearPreviewContent();
        _imageViewer.SetSource(null);
        _volumeViewer.Clear();
        _textViewer.Clear();
        _fontView.Clear();
        _imageViewer.Visible = false;
        _volumeViewer.Visible = false;
        _textViewer.Visible = false;
        _fontView.Visible = false;
        ClearInteractiveViewers();
        _previewMessage.Text = message;
        _previewMessage.Visible = true;
        _previewMessage.BringToFront();
        SetPreviewInfo(info);
    }

    /// <summary>Catalog-wide variant: the MonoScript/MonoBehaviour scan must stay off the UI thread.</summary>
    private async Task EnsureManagedAssemblyDirectoryAsync(IReadOnlyCollection<AssetEntry> entries)
    {
        if (!NeedsAssemblyPrompt()) return;
        var catalog = _catalog!;
        bool needed;
        try
        {
            needed = await Task.Run(() => entries.Any(entry => NeedsAssemblyPrompt(entry, catalog)))
                .ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
            NotSupportedException or OverflowException or InvalidOperationException or ObjectDisposedException)
        {
            _hostDiagnostics.Warning(AppI18n.T("app.diagnostics.assemblyScanFailed", ex.Message), exception: ex);
            return;
        }

        if (!needed || _closing || IsDisposed) return;
        PromptManagedAssemblyDirectory();
    }

    private bool NeedsAssemblyPrompt() =>
        !_closing && !IsDisposed && string.IsNullOrWhiteSpace(_settings.AssemblyDirectory) &&
        !_managedAssemblyPromptDeclined && _catalog is not null;

    private static bool NeedsAssemblyPrompt(AssetEntry entry, AssetCatalog catalog) =>
        entry.ClassId == (int)Core.Formats.SerializedFile.ClassId.MonoScript ||
        (entry.ClassId == (int)Core.Formats.SerializedFile.ClassId.MonoBehaviour && !entry.HasTypeTree &&
         !IsLive2DScript(entry, catalog));

    private void PromptManagedAssemblyDirectory()
    {
        using var dialog = new FolderBrowserDialog
        {
            ShowNewFolderButton = false,
        };
        if (!string.IsNullOrEmpty(_settings.LastOpenDirectory)) dialog.SelectedPath = _settings.LastOpenDirectory;
        if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            _settings.AssemblyDirectory = dialog.SelectedPath;
            SaveSettings();
            _statusLabel.Text = AppI18n.T("app.status.managedFolderSet", dialog.SelectedPath);
        }
        else
        {
            _managedAssemblyPromptDeclined = true;
            _statusLabel.Text = AppI18n.T("app.status.managedFolderNone");
        }
    }

    private static bool IsLive2DScript(AssetEntry entry, AssetCatalog catalog)
    {
        try
        {
            var view = MonoBehaviourView.Read(entry);
            var script = view.ResolveScript(catalog, entry.File);
            return string.Equals(script?.AssemblyName, "Live2D.Cubism", StringComparison.OrdinalIgnoreCase) ||
                   (script?.FullName.Contains("Cubism", StringComparison.Ordinal) ?? false);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or
            NotSupportedException or OverflowException or InvalidOperationException or ObjectDisposedException)
        {
            return false;
        }
    }

    private void ClearInteractiveViewers()
    {
        _modelViewer.Clear();
        _audioViewer.Clear();
        _videoViewer.Clear();
        _volumeViewer.Clear();
        _modelViewer.Visible = false;
        _audioViewer.Visible = false;
        _videoViewer.Visible = false;
        _volumeViewer.Visible = false;
    }

    /// <summary>Draws asset information over the preview surface, like AnimeStudio's overlay label.</summary>
    private void SetPreviewInfo(string? info)
    {
        _previewInfoText = info;
        var text = _displayAssetInfo ? info : null;
        _imageViewer.InfoText = text;
        _volumeViewer.InfoText = text;
        _audioViewer.SetInfoText(text);
        // Text/other text-only previews render the same overlay area; an info panel there only
        // obscures the first lines. AnimeStudio only shows it for image previews.
        _textViewer.InfoText = null;
        _fontView.InfoText = null;
    }

    private void ClearPreview()
    {
        CancelPreview();
        ShowPreviewMessage(AppI18n.T("app.preview.selectAsset"));
    }

    private void ClearPreviewContent()
    {
        var current = _currentPreview;
        _currentPreview = null;
        if (current is not null)
        {
            _imageViewer.SetSource(null); _textViewer.Clear(); _fontView.Clear();
            ClearInteractiveViewers();
            RetireContent(current);
        }
    }

    private void RetireContent(PreviewContent content)
    {
        var idle = Task.WhenAll(_imageViewer.WhenIdleAsync(), _textViewer.WhenIdleAsync(),
            _videoViewer.WhenIdleAsync(), _volumeViewer.WhenIdleAsync());
        TrackPresentation(ReleaseContentAsync(content, idle));
    }

    private static async Task ReleaseContentAsync(PreviewContent content, Task idle)
    {
        await idle.ConfigureAwait(false);
        await Task.Run(content.Dispose).ConfigureAwait(false);
    }

    private void CancelPreview()
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;
        _previewGeneration++;
        if (_previewProgressPanel is not null) _previewProgressPanel.Visible = false;
    }

    private void OnPreviewReadFailed(Exception exception)
    {
        if (IsDisposed || _closing) return;
        var entry = _lastSelectedEntry;
        _session?.Diagnostics.Add(new(Core.Diagnostics.DiagnosticSeverity.Error,
            AppI18n.T("app.diagnostics.previewReadFailed", exception.Message), entry?.File.DisplayPath,
            entry?.Info.DataOffset ?? -1, entry?.PathId, exception));
        _statusLabel.Text = AppI18n.T("app.preview.failedWith", exception.Message);
    }

    private void UpdateDump(AssetEntry? entry)
    {
        if (entry is null)
        {
            ShowDumpMessage(AppI18n.T("app.preview.selectForDump"));
            return;
        }
        // Refresh the visible Dump tab after an export without disturbing an inactive tab.
        if (_rightTabs.SelectedTab == _dumpPage) ShowPreview(entry);
    }

    private void ApplyDump(PreviewContent content)
    {
        if (content.Kind == PreviewKind.Failure)
        {
            ShowDumpMessage(content.FailureMessage ?? AppI18n.T("app.preview.dumpFailed"));
            content.Dispose(); return;
        }
        var previous = _currentDump;
        _dumpViewer.SetDocument(content.Document);
        _dumpViewer.Visible = true; _dumpMessage.Visible = false;
        _currentDump = content;
        if (previous is not null) RetireDump(previous);
    }

    private void ShowDumpMessage(string message)
    {
        _dumpViewer.Clear(); _dumpViewer.Visible = false;
        _dumpMessage.Text = message; _dumpMessage.Visible = true;
        ClearDumpContent();
    }

    private void ClearDumpContent()
    {
        var previous = _currentDump; _currentDump = null;
        if (previous is not null) RetireDump(previous);
    }

    private void RetireDump(PreviewContent content) => TrackPresentation(ReleaseContentAsync(content, _dumpViewer.WhenIdleAsync()));
}
