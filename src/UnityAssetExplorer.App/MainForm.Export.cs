using System.Globalization;
using UnityAssetExplorer.App.Dialogs;
using UnityAssetExplorer.App.Ui;
using UnityAssetExplorer.Core.Assets.Live2D;
using UnityAssetExplorer.Core.Assets.Spine;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Session;
using UnityAssetExplorer.Native.Assets.Animation.Acl;
using UnityAssetExplorer.Native.Assets.Animation.Fbx;
using UnityAssetExplorer.Native.Assets.Shader;

namespace UnityAssetExplorer.App;

public sealed partial class MainForm
{
    private enum ExportScope
    {
        All,
        Selected,
        Filtered,
    }

    private async void OnExportAll(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Export, ExportScope.All);

    private async void OnExportSelected(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Export, ExportScope.Selected);

    private async void OnExportFiltered(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Export, ExportScope.Filtered);

    private async void OnExportAllRaw(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Raw, ExportScope.All);

    private async void OnExportSelectedRaw(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Raw, ExportScope.Selected);

    private async void OnExportFilteredRaw(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Raw, ExportScope.Filtered);

    private async void OnExportAllDump(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Dump, ExportScope.All);

    private async void OnExportSelectedDump(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Dump, ExportScope.Selected);

    private async void OnExportFilteredDump(object? sender, EventArgs e) =>
        await ExportAsync(ExportMode.Dump, ExportScope.Filtered);

    private async void OnExportLive2DAll(object? sender, EventArgs e) =>
        await ExportLive2DAsync(null);

    private async void OnExportLive2DSelected(object? sender, EventArgs e) =>
        await ExportLive2DAsync(GetSelectedEntries());

    private async Task ExportLive2DAsync(IReadOnlyCollection<AssetEntry>? selectedEntries)
    {
        if (_busy || _closing) { _statusLabel.Text = AppI18n.T("app.error.abortFirst"); return; }
        var catalog = _catalog;
        var session = _session;
        if (catalog is null || session is null) { _statusLabel.Text = AppI18n.T("app.error.openGameFolder"); return; }
        if (selectedEntries is { Count: 0 }) { _statusLabel.Text = AppI18n.T("app.error.noAssetsSelected"); return; }

        using var dialog = new FolderBrowserDialog
        {
            ShowNewFolderButton = true,
        };
        if (!string.IsNullOrEmpty(_settings.LastExportDirectory)) dialog.SelectedPath = _settings.LastExportDirectory;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings.LastExportDirectory = dialog.SelectedPath;
        SaveSettings();

        var token = BeginOperation(indeterminate: false);
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 1;
        _progressBar.Value = 0;
        _statusLabel.Text = selectedEntries is null
            ? AppI18n.T("app.live2d.scanningAll")
            : AppI18n.T("app.live2d.scanningSelected");
        using var progress = new SampledProgress<Live2DProgress>(value =>
        {
            if (IsDisposed || _closing) return;
            _progressBar.Maximum = Math.Max(1, value.Total);
            _progressBar.Value = Math.Clamp(value.Completed, 0, Math.Max(1, value.Total));
            _statusLabel.Text = AppI18n.T("app.live2d.progress", value.Completed, value.Total,
                value.Model is null ? string.Empty : value.Model);
        }, static (left, right) => left.Completed.CompareTo(right.Completed));
        try
        {
            var summary = await _loadWork.Run(workerToken => Live2DExport.Export(catalog,
                new Live2DExportOptions(dialog.SelectedPath)
                {
                    PreferOriginalAssets = _settings.PreferOriginalLive2DTextAssets,
                    SelectedEntries = selectedEntries,
                    MaxDegreeOfParallelism = _settings.MaxDegreeOfParallelism,
                }, session.Diagnostics, progress, workerToken), token).ConfigureAwait(true);
            progress.Dispose();
            _statusLabel.Text = summary.ModelCount == 0
                ? AppI18n.T("app.live2d.noneFound")
                : AppI18n.T("app.live2d.done", summary.ModelCount, summary.FileCount);
            if (summary.ModelCount == 0)
                MessageBox.Show(this,
                    selectedEntries is null
                        ? AppI18n.T("app.live2d.noneAll")
                        : AppI18n.T("app.live2d.noneSelected"),
                    AppI18n.T("app.advanced.cubism"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) { _statusLabel.Text = AppI18n.T("app.live2d.canceled"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or OverflowException)
        {
            progress.Dispose();
            ShowError(AppI18n.T("app.live2d.failed"), ex.Message);
        }
        finally { progress.Dispose(); EndOperation(); ScheduleMemoryReclaim(); }
    }

    private async void OnExportSpineAll(object? sender, EventArgs e) =>
        await ExportSpineAsync(null);

    private async void OnExportSpineSelected(object? sender, EventArgs e) =>
        await ExportSpineAsync(GetSelectedEntries());

    private async Task ExportSpineAsync(IReadOnlyCollection<AssetEntry>? selectedEntries)
    {
        if (_busy || _closing) { _statusLabel.Text = AppI18n.T("app.error.abortFirst"); return; }
        var catalog = _catalog;
        var session = _session;
        if (catalog is null || session is null) { _statusLabel.Text = AppI18n.T("app.error.openGameFolder"); return; }
        if (selectedEntries is { Count: 0 }) { _statusLabel.Text = AppI18n.T("app.error.noAssetsSelected"); return; }

        using var dialog = new FolderBrowserDialog
        {
            ShowNewFolderButton = true,
        };
        if (!string.IsNullOrEmpty(_settings.LastExportDirectory)) dialog.SelectedPath = _settings.LastExportDirectory;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings.LastExportDirectory = dialog.SelectedPath;
        SaveSettings();

        var token = BeginOperation(indeterminate: false);
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = 1;
        _progressBar.Value = 0;
        _statusLabel.Text = selectedEntries is null
            ? AppI18n.T("app.spine.scanningAll")
            : AppI18n.T("app.spine.scanningSelected");
        using var progress = new SampledProgress<SpineProgress>(value =>
        {
            if (IsDisposed || _closing) return;
            _progressBar.Maximum = Math.Max(1, value.Total);
            _progressBar.Value = Math.Clamp(value.Completed, 0, Math.Max(1, value.Total));
            _statusLabel.Text = AppI18n.T("app.spine.progress", value.Completed, value.Total,
                value.Model is null ? string.Empty : value.Model);
        }, static (left, right) => left.Completed.CompareTo(right.Completed));
        try
        {
            var summary = await _loadWork.Run(workerToken => SpineExport.Export(catalog,
                new SpineExportOptions(dialog.SelectedPath)
                {
                    AssemblyDirectory = string.IsNullOrWhiteSpace(_settings.AssemblyDirectory)
                        ? null
                        : _settings.AssemblyDirectory,
                    SelectedEntries = selectedEntries,
                    MaxDegreeOfParallelism = _settings.MaxDegreeOfParallelism,
                }, session.Diagnostics, progress, workerToken), token).ConfigureAwait(true);
            progress.Dispose();
            _statusLabel.Text = summary.ModelCount == 0
                ? AppI18n.T("app.spine.noneFound")
                : AppI18n.T("app.spine.done", summary.ModelCount, summary.FileCount);
            if (summary.ModelCount == 0)
                MessageBox.Show(this,
                    selectedEntries is null
                        ? AppI18n.T("app.spine.noneAll")
                        : AppI18n.T("app.spine.noneSelected"),
                    AppI18n.T("app.advanced.spine"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (OperationCanceledException) { _statusLabel.Text = AppI18n.T("app.spine.canceled"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or OverflowException)
        {
            progress.Dispose();
            ShowError(AppI18n.T("app.spine.failed"), ex.Message);
        }
        finally { progress.Dispose(); EndOperation(); ScheduleMemoryReclaim(); }
    }

    private void OnExportOptions(object? sender, EventArgs e)
    {
        if (_closing) return;
        using var dialog = new ExportOptionsDialog(_settings);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            SaveSettings();
            _statusLabel.Text = AppI18n.T("app.status.exportOptionsUpdated");
        }
    }

    private async Task ExportAsync(ExportMode mode, ExportScope scope)
    {
        if (_busy || _closing)
        {
            _statusLabel.Text = AppI18n.T("app.error.abortFirst");
            return;
        }

        var session = _session;
        var catalog = _catalog;
        if (session is null || catalog is null)
        {
            _statusLabel.Text = AppI18n.T("app.error.openFirst");
            return;
        }

        IReadOnlyList<AssetEntry> entries = scope switch
        {
            ExportScope.All => catalog.Entries.Where(entry => _typeSupport.IsSupported(entry)).ToArray(),
            ExportScope.Filtered => _visibleRows.Select(static row => row.Entry).ToArray(),
            ExportScope.Selected => GetSelectedEntries(),
            _ => Array.Empty<AssetEntry>(),
        };
        if (entries.Count == 0)
        {
            _statusLabel.Text = AppI18n.T("app.error.noAssetsSelected");
            return;
        }

        await EnsureManagedAssemblyDirectoryAsync(entries);
        if (_closing || IsDisposed) return;
        if (_busy || !ReferenceEquals(_session, session) || !ReferenceEquals(_catalog, catalog))
        {
            _statusLabel.Text = AppI18n.T("app.error.sessionChanged");
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            ShowNewFolderButton = true,
        };
        if (!string.IsNullOrEmpty(_settings.LastExportDirectory))
        {
            dialog.SelectedPath = _settings.LastExportDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _settings.LastExportDirectory = dialog.SelectedPath;
        SaveSettings();

        var parallelism = _settings.MaxDegreeOfParallelism > 0 || _settings.MaxDegreeOfParallelism == -1
            ? _settings.MaxDegreeOfParallelism
            : Environment.ProcessorCount;
        using var aclDecoder = new AnimeStudioAclDecoder(_settings.Cache);
        using var fbxExporter = new FbxNativeExporter();
        var options = new ExportOptions
        {
            OutputDirectory = dialog.SelectedPath,
            Layout = _settings.Layout,
            Mode = mode,
            RestoreTextAssetExtension = _settings.RestoreTextAssetExtension,
            MaxDegreeOfParallelism = parallelism,
            AssemblyDirectory = string.IsNullOrWhiteSpace(_settings.AssemblyDirectory)
                ? null
                : _settings.AssemblyDirectory,
            BindAnimatorAnimationClips = _settings.BindAnimatorAnimationClips,
            ModelTextureStorage = _settings.ModelTextureStorage,
            AnimatorExportFormat = _settings.AnimatorExportFormat,
            AudioClipExportFormat = _settings.AudioClipExportFormat,
            Texture3DExportFormat = _settings.Texture3DExportFormat,
            FbxExporter = fbxExporter,
            Cache = _settings.Cache,
            AclDecoder = aclDecoder,
        };

        var cancellationToken = BeginOperation(indeterminate: false);
        _progressBar.Style = ProgressBarStyle.Continuous;
        _progressBar.Minimum = 0;
        _progressBar.Maximum = Math.Max(1, entries.Count);
        _progressBar.Value = 0;
        _statusLabel.Text = AppI18n.T("app.export.preparing", 0, entries.Count, ExportModeText(mode));
        using var progress = new SampledProgress<AssetExportProgress>(value =>
        {
            if (IsDisposed || _closing) return;
            var total = Math.Max(1, value.Total);
            _progressBar.Maximum = total;
            _progressBar.Value = Math.Clamp(value.Completed, 0, total);
            if (value.Stage == AssetExportStage.Planning)
            {
                var planningName = value.Current is null ? string.Empty : value.Current.Name;
                _statusLabel.Text = AppI18n.T("app.export.planning",
                    value.Completed, value.Total, planningName);
                return;
            }

            // The completion report carries no current item; the summary below replaces the text.
            if (value.Current is null)
            {
                if (value.Stage == AssetExportStage.Exporting && value.Completed == 0)
                    _statusLabel.Text = AppI18n.T("app.export.exporting", 0, value.Total);
                return;
            }

            // Publication items are reported in completion order; Completed includes written,
            // duplicate, skipped and failed results. Speeds are cumulative for this run.
            var seconds = value.Elapsed.TotalSeconds;
            var megabytesPerSecond = seconds > 0 ? value.BytesWritten / (1024.0 * 1024.0) / seconds : 0;
            var exportsPerSecond = seconds > 0 ? value.Completed / seconds : 0;
            var type = value.Current?.TypeName ?? string.Empty;
            var path = FormatExportPath(value.Path);
            var item = path.Length == 0 ? type : $"{type} -> {path}";
            _statusLabel.Text = AppI18n.T("app.export.progress",
                value.Completed, value.Total, megabytesPerSecond, exportsPerSecond, item);
        }, static (left, right) =>
        {
            var stage = left.Stage.CompareTo(right.Stage);
            return stage == 0 ? left.Completed.CompareTo(right.Completed) : stage;
        });
        try
        {
            var summary = await _loadWork.Run(workerToken =>
            {
                using var disassembler = new D3DCompilerDisassembler();
                var registry = BuiltInExporters.CreateRegistry(disassembler);
                var runner = new AssetExportSession(catalog, options, registry, session.Diagnostics);
                return runner.Run(entries, progress, workerToken);
            }, cancellationToken).ConfigureAwait(true);
            progress.Dispose();

            _statusLabel.Text = AppI18n.T("app.export.done",
                summary.Written, summary.Duplicates, summary.Skipped, summary.Failed);
            UpdateDump(GetSelectedEntry());
            if (summary.Failed > 0)
            {
                MessageBox.Show(this,
                    AppI18n.T("app.export.failedDetail", summary.Failed),
                    AppI18n.T("app.menu.export"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = AppI18n.T("app.export.canceled");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or OverflowException or ObjectDisposedException)
        {
            progress.Dispose();
            ShowError(AppI18n.T("app.export.failed"), ex.Message);
        }
        finally
        {
            progress.Dispose();
            EndOperation();
            ScheduleMemoryReclaim();
        }
    }

    private static string ExportModeText(ExportMode mode) => mode switch
    {
        ExportMode.Raw => AppI18n.T("export.mode.raw"),
        ExportMode.Dump => AppI18n.T("export.mode.dump"),
        _ => AppI18n.T("export.mode.export"),
    };

    /// <summary>
    /// Status-bar path: keep the drive root and the complete file name, collapse every intermediate
    /// directory to a single "...". Deliberately not a middle-ellipsis or measurement pass: the
    /// file name may extend past the status strip without truncation.
    /// </summary>
    private static string FormatExportPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return string.Empty;
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        if (name.Length == 0) return trimmed;

        var root = Path.GetPathRoot(trimmed);
        var directory = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(root))
        {
            return string.IsNullOrEmpty(directory) ? name : "..." + Path.DirectorySeparatorChar + name;
        }

        var rootOnly = Path.TrimEndingDirectorySeparator(root);
        var sameAsRoot = string.Equals(directory, rootOnly, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(directory, root, StringComparison.OrdinalIgnoreCase);
        return Path.Combine(root, sameAsRoot ? name : "..." + Path.DirectorySeparatorChar + name);
    }
}

