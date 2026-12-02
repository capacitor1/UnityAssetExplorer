using UnityAssetExplorer.App.Dialogs;
using UnityAssetExplorer.App.Preview;
using UnityAssetExplorer.App.Ui;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Games;
using UnityAssetExplorer.Core.Session;
using UnityAssetExplorer.Native.Formats.Oodle;

namespace UnityAssetExplorer.App;

public sealed partial class MainForm
{
    private static AssetSession CreateSession(Settings.AppSettings settings, string? unityVersionOverride)
    {
        var textureDecoding = new Core.Assets.Texture2D.TextureDecodingOptions
        {
            BcDecoder = settings.BcDecoder,
            PreserveHdrTextures = settings.PreserveHdrTextures,
        };
        // The generic UnityCN plugin takes the selected key from the host key list. No key means
        // no session; the load gate opens the key dialog before this worker starts.
        byte[]? unityCnKey = null;
        if (GamePluginRegistry.RequiresUnityCnKey(settings.ProfileId))
        {
            var keyStore = Settings.UnityCnKeyStore.Load();
            var keyId = ParseUnityCnKeyId(settings.UnityCnKeyId);
            if (!keyStore.TryGetKey(keyId, out unityCnKey, out var keyError))
            {
                throw new InvalidOperationException(keyError ?? AppI18n.T("app.error.noUnityCnKey"));
            }
        }

        // Ooz is a lazily loaded host-owned decoder. Passing it to every profile keeps the
        // App free of game names while plugins that need Oodle can use it.
        var decoder = new OozBlockDecoder();
        try
        {
            var session = AssetSession.Create(settings.Cache,
                GamePluginRegistry.Resolve(settings.ProfileId, decoder, unityCnKey), textureDecoding,
                unityVersionOverride);
            session.AddOwnedResource(decoder);
            return session;
        }
        catch
        {
            decoder.Dispose();
            throw;
        }
    }

    private async void OnLoadFile(object? sender, EventArgs e)
    {
        if (_closing) return;
        if (_busy)
        {
            ShowBusyMessage();
            return;
        }

        using var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = AppI18n.T("common.filterAll"),
            RestoreDirectory = true,
        };
        if (!string.IsNullOrEmpty(_settings.LastOpenDirectory))
        {
            dialog.InitialDirectory = _settings.LastOpenDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var files = dialog.FileNames;
        if (files.Length == 0)
        {
            return;
        }

        _settings.LastOpenDirectory = Path.GetDirectoryName(files[0]);
        SaveSettings();
        await LoadInputAsync(files, Path.GetFileName(files[0]));
    }

    private async void OnLoadFolder(object? sender, EventArgs e)
    {
        if (_closing) return;
        if (_busy)
        {
            ShowBusyMessage();
            return;
        }

        using var dialog = new FolderBrowserDialog
        {
            ShowNewFolderButton = true,
        };
        if (!string.IsNullOrEmpty(_settings.LastOpenDirectory))
        {
            dialog.SelectedPath = _settings.LastOpenDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _settings.LastOpenDirectory = dialog.SelectedPath;
        SaveSettings();
        await LoadInputAsync(EnumerateFolder(dialog.SelectedPath), GetFolderDisplayName(dialog.SelectedPath));
    }

    private async void OnDragDropAsync(object? sender, DragEventArgs e)
    {
        if (_closing) return;
        if (_busy)
        {
            ShowBusyMessage();
            return;
        }
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }

        try
        {
            if (paths.Length == 1 && Directory.Exists(paths[0]))
            {
                _settings.LastOpenDirectory = paths[0];
                SaveSettings();
                await LoadInputAsync(EnumerateFolder(paths[0]), GetFolderDisplayName(paths[0]));
                return;
            }

            var files = paths.Where(File.Exists).ToArray();
            if (files.Length == 0)
            {
                return;
            }

            _settings.LastOpenDirectory = Path.GetDirectoryName(files[0]);
            SaveSettings();
            await LoadInputAsync(files, Path.GetFileName(files[0]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowError(AppI18n.T("app.error.loadInput"), ex.Message);
        }
    }

    private static void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            e.Effect = DragDropEffects.Copy;
        }
    }

    private async void OnReset(object? sender, EventArgs e)
    {
        if (_busy || _closing)
        {
            _statusLabel.Text = AppI18n.T("app.error.abortFirst");
            return;
        }

        BeginOperation();
        try
        {
            await StopPreviewWorkAsync();
            if (_closing) return;
            await DetachSessionAsync();
            if (_closing) return;
            _previewWork = new BackgroundWorkScope();
            Text = _titleBase; _statusLabel.Text = AppI18n.T("app.status.ready");
            ShowPreviewMessage(AppI18n.T("app.preview.openPrompt"));
            // Disposal has already detached the catalog and TempCache. Automatic reclaim is opt-in
            // because a compaction/trim after Reset can pause the UI for noticeable time.
            if (_settings.AutoMemoryReclaim)
                await Task.Run(() => MemoryReclaimer.Reclaim(_settings.AggressiveMemoryReclaim)).ConfigureAwait(true);
        }
        catch (Exception ex) { if (!_closing) ShowError(AppI18n.T("app.error.resetFailed"), ex.Message); }
        finally { EndOperation(); }
    }

    /// <summary>Runs one reclaim after a large operation has released its temporary objects.</summary>
    private void ScheduleMemoryReclaim()
    {
        if (!_settings.AutoMemoryReclaim) return;
        var generation = ++_memoryReclaimGeneration;
        var aggressive = _settings.AggressiveMemoryReclaim;
        _ = Task.Run(async () =>
        {
            await Task.Delay(200).ConfigureAwait(false);
            if (_closing || generation != Volatile.Read(ref _memoryReclaimGeneration) || !_settings.AutoMemoryReclaim) return;
            MemoryReclaimer.Reclaim(aggressive);
        });
    }

    private async void OnReclaimMemory(object? sender, EventArgs e)
    {
        if (_busy)
        {
            _statusLabel.Text = AppI18n.T("app.error.abortFirst");
            return;
        }

        _statusLabel.Text = AppI18n.T("app.status.reclaimingMemory");
        // The manual menu command is always the thorough mode; the Aggressive option only
        // controls automatic reclaim after large operations.
        await Task.Run(() => MemoryReclaimer.Reclaim(aggressive: true)).ConfigureAwait(true);
        if (!_closing && !IsDisposed)
            _statusLabel.Text = AppI18n.T("app.status.memoryReclaimed");
    }

    private void OnAbort(object? sender, EventArgs e)
    {
        if (_operationCts is null)
        {
            return;
        }

        _statusLabel.Text = AppI18n.T("app.status.aborting");
        _operationCts.Cancel();
    }

    private void OnExit(object? sender, EventArgs e) => Close();

    private void OnSelectGame(object? sender, EventArgs e)
    {
        if (_closing) return;
        using var dialog = new ProfileDialog(_settings.ProfileId);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedProfileId is null)
        {
            return;
        }

        _settings.ProfileId = dialog.SelectedProfileId;
        SaveSettings();
        _unityVersionOverride = null;
        var fixedVersion = GamePluginRegistry.FixedUnityVersion(_settings.ProfileId);
        _statusLabel.Text = fixedVersion is not null
            ? AppI18n.T("app.status.profileFixedVersion", _settings.ProfileId, fixedVersion)
            : GamePluginRegistry.RequiresUnityCnKey(_settings.ProfileId)
                ? AppI18n.T("app.status.profileCn")
                : AppI18n.T("app.status.profileSet", _settings.ProfileId);
    }

    private void OnSelectUnityCnKey(object? sender, EventArgs e)
    {
        if (_closing) return;
        var currentId = ParseUnityCnKeyId(_settings.UnityCnKeyId);
        using var dialog = new UnityCnKeyDialog(currentId);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        _settings.UnityCnKeyId = dialog.SelectedKeyId.ToString("D");
        SaveSettings();
        _statusLabel.Text = dialog.SelectedKeyId == Guid.Empty
            ? AppI18n.T("app.status.keyCleared")
            : AppI18n.T("app.status.keySelectedReload");
    }

    private void OnCustomUnityVersion(object? sender, EventArgs e)
    {
        if (_closing) return;
        var fixedVersion = GamePluginRegistry.FixedUnityVersion(_settings.ProfileId);
        using var dialog = new UnityVersionDialog(_unityVersionOverride, fixedVersion, _loadedUnityVersions);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        if (dialog.IsFixed)
        {
            _statusLabel.Text = AppI18n.T("app.status.unityVersionFixed", fixedVersion, _settings.ProfileId);
            return;
        }

        _unityVersionOverride = dialog.SelectedVersion;
        _statusLabel.Text = _unityVersionOverride is null
            ? AppI18n.T("app.status.unityVersionAuto")
            : AppI18n.T("app.status.unityVersionSet", _unityVersionOverride);
    }

    private static LoadedUnityVersion[] BuildLoadedUnityVersions(IReadOnlyList<AssetFile> files)
    {
        if (files.Count == 0)
        {
            return [];
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var file in files)
        {
            if (!counts.TryGetValue(file.UnityVersion, out var count))
            {
                order.Add(file.UnityVersion);
            }

            counts[file.UnityVersion] = count + 1;
        }

        var versions = new LoadedUnityVersion[order.Count];
        for (var index = 0; index < order.Count; index++)
        {
            var version = order[index];
            versions[index] = new LoadedUnityVersion(version, counts[version]);
        }

        return versions;
    }

    /// <summary>
    /// Unity (CN) cannot open anything without a key. If the saved index is missing or invalid,
    /// tell the user and open the key list; canceling aborts the load instead of trying a bad key.
    /// </summary>
    private bool EnsureUnityCnKeySelected()
    {
        if (!GamePluginRegistry.RequiresUnityCnKey(_settings.ProfileId))
        {
            return true;
        }

        var keyStore = Settings.UnityCnKeyStore.Load();
        var currentId = ParseUnityCnKeyId(_settings.UnityCnKeyId);
        if (keyStore.TryGetKey(currentId, out _, out _))
        {
            return true;
        }

        _statusLabel.Text = AppI18n.T("app.status.cnRequiresKey");
        MessageBox.Show(this,
            AppI18n.T("app.error.keyRequiredPrompt"),
            AppI18n.T("app.dialog.keyRequired"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        using var dialog = new UnityCnKeyDialog(currentId);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.SelectedKeyId == Guid.Empty)
        {
            _statusLabel.Text = AppI18n.T("app.status.noKeyLoaded");
            return false;
        }

        _settings.UnityCnKeyId = dialog.SelectedKeyId.ToString("D");
        SaveSettings();

        var updated = Settings.UnityCnKeyStore.Load();
        if (!updated.TryGetKey(dialog.SelectedKeyId, out _, out var error))
        {
            ShowError(AppI18n.T("app.dialog.key"), error ?? AppI18n.T("app.error.keyUnusable"));
            return false;
        }

        _statusLabel.Text = AppI18n.T("app.status.keySelected", updated.DisplayNameAt(dialog.SelectedKeyId));
        return true;
    }

    private static Guid ParseUnityCnKeyId(string text) =>
        Guid.TryParse(text, out var id) ? id : Guid.Empty;

    private async Task LoadInputAsync(IEnumerable<string> files, string displayName)
    {
        if (_busy || _closing)
        {
            _statusLabel.Text = AppI18n.T("app.error.abortFirst");
            return;
        }

        if (!EnsureUnityCnKeySelected())
        {
            return;
        }

        var cancellationToken = BeginOperation(indeterminate: false);
        BeginLoadProgress(files is IReadOnlyList<string> knownFiles ? knownFiles.Count : 0);
        var settings = _settings.Snapshot();
        var unityVersionOverride = _unityVersionOverride;
        _statusLabel.Text = files is IReadOnlyList<string>
            ? AppI18n.T("app.status.loading") : AppI18n.T("app.status.enumerating");
        AssetSession? session = null;
        var completed = false;
        IProgress<AssetLoadProgress> progress = _loadProgressMailbox
            ?? throw new InvalidOperationException("Load progress was not initialized.");

        try
        {
            var result = await _loadWork.Run(workerToken =>
            {
                // Folder enumeration can itself take time. It is cancellable and off the UI
                // thread, just like parsing; the progress consumer never holds a Core lock.
                var fileList = files as IReadOnlyList<string> ?? CollectInputFiles(files, workerToken);
                var loadDegree = settings.MaxDegreeOfParallelism == -1
                    ? Environment.ProcessorCount : settings.MaxDegreeOfParallelism;
                var created = CreateSession(settings, unityVersionOverride);
                try
                {
                    // Core owns deterministic merging, per-input failure isolation and progress.
                    // The host schedules one CPU/I/O worker operation, not one UI task per file.
                    var catalog = created.LoadFiles(fileList, loadDegree, progress, workerToken);
                    var typeSupport = new AssetTypeSupport(created.Plugin.Exporters);
                    var rows = AssetRow.CreateRows(catalog, created.Diagnostics, loadDegree, progress, created.Cache, workerToken, typeSupport);
                    var listData = AssetListData.Prepare(catalog, created.Files, progress, workerToken);
                    var versions = BuildLoadedUnityVersions(created.Files);
                    return (Session: created, Catalog: catalog, Rows: rows, ListData: listData, Versions: versions);
                }
                catch
                {
                    created.Dispose();
                    throw;
                }
            }, cancellationToken);

            session = result.Session;
            DrainLoadProgress();
            if (session.Files.Count == 0)
            {
                foreach (var diagnostic in session.Diagnostics.Snapshot()) _hostDiagnostics.Add(diagnostic);
                _statusLabel.Text = AppI18n.T("app.status.noUnityFile");
                return;
            }

            ReportLoadProgress(new(AssetLoadStage.PreparingAssetList, session.Files.Count, checked(session.Files.Count + 1),
                AppI18n.T("app.load.finishingPreview")));
            await StopPreviewWorkAsync();
            if (_closing) return;
            cancellationToken.ThrowIfCancellationRequested();
            ReportLoadProgress(new(AssetLoadStage.PreparingAssetList, session.Files.Count, checked(session.Files.Count + 1),
                AppI18n.T("app.load.releasingCache")));
            await DetachSessionAsync();
            if (_closing) return;
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                BindSession(session, result.Catalog, result.Rows, result.ListData, result.Versions, displayName);
            }
            catch
            {
                // Binding can fail after the form has already adopted the session. Detach first so
                // this method keeps exactly one owner and no field keeps a disposed instance.
                try
                {
                    await DetachSessionAsync();
                    session = null;
                }
                catch (Exception cleanupError)
                {
                    _hostDiagnostics.Error(AppI18n.T("app.diagnostics.detachFailed", cleanupError.Message),
                        exception: cleanupError);
                }

                throw;
            }

            completed = true;
            session = null;
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = AppI18n.T("app.status.loadCanceled");
        }
        catch (Exception ex) when (IsFileOpenFailure(ex) || ex is InvalidOperationException or ObjectDisposedException)
        {
            ShowError(AppI18n.T("app.error.loadInput"), ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Anything unexpected becomes a diagnostic plus a status error instead of escaping the
            // async void menu handler and losing the load state.
            _hostDiagnostics.Error(AppI18n.T("app.diagnostics.loadingFailed", ex.Message), exception: ex);
            if (!_closing && !IsDisposed) ShowError(AppI18n.T("app.error.loadInput"), ex.Message);
        }
        finally
        {
            EndLoadProgress(completed);
            try
            {
                // Failed/canceled/unbound loads may own thousands of cache files. Deleting
                // those is lifecycle work, not UI painting, and cleanup itself is not canceled.
                if (session is { } unbound) await Task.Run(unbound.Dispose);
            }
            finally { EndOperation(); }
        }
    }

    private void BindSession(AssetSession session, AssetCatalog catalog, AssetRow[] rows,
        AssetListData listData, LoadedUnityVersion[] loadedUnityVersions, string displayName)
    {
        // The old view and backing cache have already been retired, with disposal off-thread.
        _previewWork = new BackgroundWorkScope();
        _typeSupport = new AssetTypeSupport(session.Plugin.Exporters);
        _session = session;
        _catalog = catalog;
        _loadedUnityVersions = loadedUnityVersions;
        _previewService = new PreviewService(session, catalog);

        _allRows = rows;
        _supportedRows = Array.FindAll(rows, static row => row.IsSupported);

        _visibleRows = _showAllTypes ? _allRows : _supportedRows;
        _sortColumn = -1;
        _sortReverse = false;
        _listSearch.Text = string.Empty;
        _filterTimer.Stop();
        _listFilterOverlay.HideOverlay();
        _assetListView.VirtualListSize = _visibleRows.Count;
        _assetListView.Invalidate();
        _lastSelectedEntry = null;
        _leftTabs.SelectedTab = _assetListPage;

        PopulateClasses(listData.Classes);
        PopulateTypeFilters(listData.Types);
        _hierarchyPlan = null;
        _hierarchyBuilt = false;
        _hierarchyGeneration++;
        _hierarchyOverlay.HideOverlay();
        _hierarchyOverlay.CancelEnabled = true;
        _managedAssemblyPromptDeclined = false;
        _sceneTreeView.ClearHierarchy();
        _dumpViewer.Clear();
        SetPreviewInfo(null);
        ShowPreviewMessage(AppI18n.T("app.preview.selectAsset"));

        UpdateTitle(session, displayName);
        var diagnostics = session.Diagnostics.Count;
        _statusLabel.Text = AppI18n.T("app.status.loaded",
            session.Files.Count, catalog.Count,
            _visibleRows.Count == catalog.Count ? string.Empty : AppI18n.T("app.status.supportedShown", _visibleRows.Count),
            diagnostics > 0 ? AppI18n.T("app.status.diagnosticsCount", diagnostics) : string.Empty);
        ScheduleMemoryReclaim();
    }

    private async Task DetachSessionAsync()
    {
        var previewService = _previewService;
        var session = _session;
        _filterTimer.Stop();
        _selectionTimer.Stop();
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        _filterCts = null;
        _hierarchyCts?.Cancel();
        _hierarchyCts?.Dispose();
        _hierarchyCts = null;
        _treeSearchCts?.Cancel(); _treeSearchCts?.Dispose(); _treeSearchCts = null;
        RetirePreview();
        _previewGeneration++;
        _filterGeneration++;
        _previewService = null;
        _session = null;
        _loadedUnityVersions = [];
        _typeSupport = AssetTypeSupport.Default;
        _catalog = null;
        _allRows = [];
        _supportedRows = [];
        _visibleRows = [];
        _lastSelectedEntry = null;
        _listFilterOverlay.HideOverlay();
        _hierarchyPlan = null;
        _hierarchyBuilt = false;
        _hierarchyGeneration++;
        _hierarchyOverlay.HideOverlay();
        _hierarchyOverlay.CancelEnabled = true;
        _managedAssemblyPromptDeclined = false;
        _assetListView.VirtualListSize = 0;
        _assetListView.SelectedIndices.Clear();
        _assetListView.Invalidate();
        _classesListView.Items.Clear();
        _classesListView.Groups.Clear();
        _sceneTreeView.ClearHierarchy();
        _dumpViewer.Clear();
        _imageViewer.SetSource(null);
        _textViewer.Clear();
        _fontView.Clear();
        _previewMessage.Visible = true;
        SetPreviewInfo(null);
        _selectedTypes.Clear();
        _allTypesItem.Checked = true;
        foreach (var item in _typeMenuItems.Values)
        {
            item.Dispose();
        }

        _typeMenuItems.Clear();
        _allTypes = [];
        _selectedTypes.Clear();
        _filterTypeMenu.DropDownItems.Clear();
        _filterTypeMenu.DropDownItems.Add(_allTypesItem);

        if (previewService is null && session is null) return;
        // RetirePreview may have added a content-release task; drain it before disposing the
        // service/session that owns the source leases.
        await Task.WhenAll(_presentations.ToArray());
        // Callers drain tracked workers and view reads first. Do not marshal synchronous Core
        // cache deletion onto the UI thread or cancel it after ownership has been detached.
        await Task.Run(() =>
        {
            try { previewService?.Dispose(); }
            finally { session?.Dispose(); }
        });
    }

    private static bool IsFileOpenFailure(Exception ex) => ex switch
    {
        AggregateException aggregate => aggregate.Flatten().InnerExceptions is { Count: > 0 } inner &&
                                        inner.All(IsFileOpenFailure),
        IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or EndOfStreamException or OverflowException => true,
        _ => false,
    };

    private static List<string> CollectInputFiles(IEnumerable<string> files, CancellationToken cancellationToken)
    {
        var result = new List<string>();
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(file);
        }
        return result;
    }

    private static IEnumerable<string> EnumerateFolder(string folder) =>
        Directory.EnumerateFiles(folder, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        });

    private void ShowBusyMessage()
        => MessageBox.Show(this, AppI18n.T("app.error.abortFirst"), "UnityAssetExplorer",
            MessageBoxButtons.OK, MessageBoxIcon.Information);

    private static string GetFolderDisplayName(string folder)
    {
        var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? folder : name;
    }
}

