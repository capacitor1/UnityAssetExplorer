using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using UnityAssetExplorer.Core.Assets.GameObject;
using UnityAssetExplorer.Core.Formats.SerializedFile;
using UnityAssetExplorer.Core.Session;
using UnityAssetExplorer.App.Preview;
using UnityAssetExplorer.App.Ui;

namespace UnityAssetExplorer.App;

public sealed partial class MainForm
{
    private void OnRetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        if ((uint)e.ItemIndex >= (uint)_visibleRows.Count)
        {
            e.Item = new ListViewItem(string.Empty);
            return;
        }

        var row = _visibleRows[e.ItemIndex];
        var item = new ListViewItem(row.Name);
        item.SubItems.Add(row.Container);
        item.SubItems.Add(row.TypeName);
        item.SubItems.Add(row.PathId.ToString(CultureInfo.InvariantCulture));
        item.SubItems.Add(row.Size.ToString(CultureInfo.InvariantCulture));
        e.Item = item;
    }

    private void OnAssetSelectionChanged(object? sender, ListViewItemSelectionChangedEventArgs e)
    {
        if (_closing || IsDisposed) return;
        if (!e.IsSelected)
        {
            if (_assetListView.SelectedIndices.Count == 0)
            {
                _lastSelectedEntry = null;
                _selectionTimer.Stop();
                ClearPreview();
                UpdateDump(null);
            }

            return;
        }

        var entry = (uint)e.ItemIndex < (uint)_visibleRows.Count ? _visibleRows[e.ItemIndex].Entry : null;
        if (entry is null)
        {
            _lastSelectedEntry = null;
            ClearPreview();
            return;
        }

        // Re-clicking the same row must not cancel and rebuild an already displayed preview.
        if (ReferenceEquals(entry, _lastSelectedEntry) &&
            (_previewCts is not null ||
             (_currentPreview is not null && _currentPreview.Kind != PreviewKind.Failure)))
        {
            return;
        }

        _lastSelectedEntry = entry;
        CancelPreview();
        _selectionTimer.Stop(); _selectionTimer.Start();
    }

    private AssetEntry? GetSelectedEntry()
    {
        var indices = _assetListView.SelectedIndices;
        if (indices.Count == 0)
        {
            return null;
        }

        var index = indices[indices.Count - 1];
        return (uint)index < (uint)_visibleRows.Count ? _visibleRows[index].Entry : null;
    }

    private List<AssetEntry> GetSelectedEntries()
    {
        var indices = _assetListView.SelectedIndices;
        var result = new List<AssetEntry>(indices.Count);
        for (var i = 0; i < indices.Count; i++)
        {
            var index = indices[i];
            if ((uint)index < (uint)_visibleRows.Count)
            {
                result.Add(_visibleRows[index].Entry);
            }
        }

        return result;
    }

    private void OnListSearchTextChanged(object? sender, EventArgs e) => StartFilter();

    private void OnSearchModeClick(object? sender, EventArgs e)
    {
        _searchMode = _searchMode switch
        {
            AssetSearchMode.Literal => AssetSearchMode.Wildcard,
            AssetSearchMode.Wildcard => AssetSearchMode.Regex,
            _ => AssetSearchMode.Literal,
        };
        _searchModeButton.Text = _searchMode switch
        {
            AssetSearchMode.Wildcard => "*",
            AssetSearchMode.Regex => "R",
            _ => "C",
        };
        _listSearch.PlaceholderText = _searchMode switch
        {
            AssetSearchMode.Wildcard => AppI18n.T("app.search.wildcardPlaceholder"),
            AssetSearchMode.Regex => AppI18n.T("app.search.regexPlaceholder"),
            _ => AppI18n.T("app.search.literalPlaceholder"),
        };
        _filterTimer.Stop();
        _ = ApplyFilterAsync();
        _listSearch.Focus();
    }

    private void OnCancelListFilter(object? sender, EventArgs e)
    {
        if (_listFilterSyntaxError)
        {
            _listFilterSyntaxError = false;
            _listFilterOverlay.HideOverlay();
            _listFilterOverlay.CancelEnabled = true;
            return;
        }

        if (_filterCts is null) return;
        _listFilterOverlay.LabelText = AppI18n.T("app.status.canceling");
        _listFilterOverlay.CancelEnabled = false;
        _filterCts.Cancel();
    }

    private void ShowListFilterOverlay(int generation)
    {
        if (_closing || IsDisposed || generation != _filterGeneration) return;
        _listFilterOverlay.CancelEnabled = true;
        _listFilterOverlay.ShowWithin(_assetListPage);
    }

    private void HideListFilterOverlay(int generation)
    {
        if (IsDisposed || generation != _filterGeneration) return;
        _listFilterOverlay.HideOverlay();
        _listFilterOverlay.CancelEnabled = true;
    }

    private void ShowListFilterSyntaxError(int generation, string error)
    {
        if (_closing || IsDisposed || generation != _filterGeneration) return;
        _listFilterSyntaxError = true;
        _listFilterOverlay.ProgressValue = 0;
        _listFilterOverlay.LabelText = AppI18n.T("app.search.syntax", error);
        _listFilterOverlay.CancelEnabled = true;
        _listFilterOverlay.CancelText = AppI18n.T("common.cancel");
        _listFilterOverlay.ShowWithin(_assetListPage);
        _statusLabel.Text = AppI18n.T("app.search.syntax", error);
    }

    private async void OnListSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        e.Handled = true;
        _filterTimer.Stop();
        await ApplyFilterAsync();
    }

    private async void OnFilterTimerTick(object? sender, EventArgs e)
    {
        _filterTimer.Stop();
        await ApplyFilterAsync();
    }

    private void StartFilter()
    {
        if (_closing || IsDisposed) return;
        _filterCts?.Cancel();
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private async Task ApplyFilterAsync()
    {
        if (_catalog is null || _closing)
        {
            return;
        }

        var queryText = _listSearch.Text.Trim();
        var mode = _searchMode;
        HashSet<int>? types = _selectedTypes.Count == 0 ? null : new HashSet<int>(_selectedTypes);
        _filterCts?.Cancel();
        _filterCts?.Dispose();
        _filterCts = new CancellationTokenSource();
        var token = _filterCts.Token;
        var generation = ++_filterGeneration;
        var sort = _sortColumn;
        var reverse = _sortReverse;
        var showUnsupported = _showAllTypes;

        if (!AssetSearchQuery.TryParse(queryText, mode, out var query))
        {
            ShowListFilterSyntaxError(generation, query.Error ?? AppI18n.T("app.search.invalidQuery"));
            return;
        }

        if (_listFilterSyntaxError)
        {
            _listFilterSyntaxError = false;
            _listFilterOverlay.CancelText = AppI18n.T("common.cancel");
            HideListFilterOverlay(generation);
        }

        var sourceRows = showUnsupported ? _allRows : _supportedRows;
        if (query.IsEmpty && types is null && sort < 0)
        {
            _assetListView.SelectedIndices.Clear();
            _visibleRows = sourceRows;
            _assetListView.VirtualListSize = sourceRows.Length;
            _assetListView.Invalidate();
            _statusLabel.Text = AppI18n.T("app.status.assetsCount", sourceRows.Length);
            HideListFilterOverlay(generation);
            return;
        }

        _statusLabel.Text = AppI18n.T("app.status.filtering");
        _listFilterOverlay.ProgressValue = 0;
        _listFilterOverlay.LabelText = AppI18n.T("app.status.filtering");
        _listFilterOverlay.CancelEnabled = true;
        var progressActive = true;
        IProgress<FilterProgress> progress = new Progress<FilterProgress>(value =>
        {
            if (!progressActive || _closing || IsDisposed || generation != _filterGeneration) return;
            _listFilterOverlay.ProgressValue = value.Value;
            _listFilterOverlay.LabelText = value.Text;
            _statusLabel.Text = value.Text;
        });
        try
        {
            var work = _previewWork.Run(workerToken =>
            {
                var filtered = types is null && query.IsEmpty
                    ? new List<AssetRow>(sourceRows)
                    : FilterRows(sourceRows, types, query, progress, workerToken);
                if (sort >= 0)
                {
                    SortRows(filtered, sort, reverse, progress, workerToken);
                }
                else
                {
                    progress.Report(new(1000, AppI18n.T("app.status.filtered", filtered.Count)));
                }
                return filtered;
            }, token);

            if (!work.IsCompleted)
            {
                var first = await Task.WhenAny(work, Task.Delay(180, token)).ConfigureAwait(true);
                if (!ReferenceEquals(first, work) && !token.IsCancellationRequested)
                {
                    ShowListFilterOverlay(generation);
                }
            }

            var rows = await work.ConfigureAwait(true);
            progressActive = false;
            if (token.IsCancellationRequested || generation != _filterGeneration || _closing ||
                showUnsupported != _showAllTypes || !ReferenceEquals(sourceRows, showUnsupported ? _allRows : _supportedRows))
            {
                return;
            }

            _assetListView.SelectedIndices.Clear();
            _visibleRows = rows;
            _assetListView.VirtualListSize = rows.Count;
            _assetListView.Invalidate();
            _statusLabel.Text = AppI18n.T("app.status.assetsShown", rows.Count, sourceRows.Length);
            if (rows.Count > 0)
            {
                _assetListView.SelectedIndices.Add(0);
            }
            else
            {
                _lastSelectedEntry = null;
                ClearPreview();
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == _filterGeneration && !_closing && !IsDisposed)
                _statusLabel.Text = AppI18n.T("app.status.filterCanceled");
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex) { if (!_closing && !IsDisposed) _statusLabel.Text = AppI18n.T("app.status.filterFailed", ex.Message); }
        finally
        {
            progressActive = false;
            HideListFilterOverlay(generation);
        }
    }

    private static List<AssetRow> FilterRows(AssetRow[] rows, HashSet<int>? types, AssetSearchQuery query,
        IProgress<FilterProgress>? progress, CancellationToken cancellationToken)
    {
        var result = new List<AssetRow>(rows.Length);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var lastReport = 0L;
        for (var i = 0; i < rows.Length; i++)
        {
            if ((i & 2047) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (watch.ElapsedMilliseconds - lastReport >= 60)
                {
                    lastReport = watch.ElapsedMilliseconds;
                    var value = (int)((long)i * 700 / rows.Length);
                    progress?.Report(new(value, AppI18n.T("app.status.filteringProgress", i, rows.Length)));
                }
            }

            var row = rows[i];
            if (types is not null && !types.Contains(row.AssetClassId))
            {
                continue;
            }

            if (!query.IsEmpty && !query.Matches(row.ToSearchCandidate(), cancellationToken))
            {
                continue;
            }

            result.Add(row);
        }

        progress?.Report(new(700, AppI18n.T("app.status.filteredProgress", result.Count, rows.Length)));
        return result;
    }

    private static void SortRows(List<AssetRow> rows, int column, bool reverse,
        IProgress<FilterProgress>? progress, CancellationToken cancellationToken)
    {
        if (rows.Count < 2)
        {
            progress?.Report(new(1000, AppI18n.T("app.status.sorted")));
            return;
        }

        var array = rows.ToArray();
        var keys = new SortKey[array.Length];
        for (var i = 0; i < array.Length; i++)
        {
            keys[i] = column switch
            {
                0 => SortKey.TextKey(array[i].Name, array[i].Ordinal),
                1 => SortKey.TextKey(array[i].Container, array[i].Ordinal),
                2 => SortKey.TextKey(array[i].TypeName, array[i].Ordinal),
                3 => SortKey.NumberKey(array[i].PathId, array[i].Ordinal),
                4 => SortKey.NumberKey(array[i].Size, array[i].Ordinal),
                _ => SortKey.NumberKey(array[i].PathId, array[i].Ordinal),
            };
        }

        var maximumComparisons = Math.Max(1d, array.Length * Math.Log2(array.Length));
        var comparer = new SortKeyComparer(reverse, progress, maximumComparisons, cancellationToken);
        try
        {
            Array.Sort(keys, array, comparer);
        }
        catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }

        rows.Clear();
        rows.AddRange(array);
        progress?.Report(new(1000, AppI18n.T("app.status.sorted")));
    }

    private readonly record struct FilterProgress(int Value, string Text);

    private readonly record struct SortKey(string? Text, long Number, int Ordinal)
    {
        public static SortKey TextKey(string text, int ordinal) => new(text, 0, ordinal);
        public static SortKey NumberKey(long number, int ordinal) => new(null, number, ordinal);
    }

    private sealed class SortKeyComparer(bool reverse, IProgress<FilterProgress>? progress,
        double maximumComparisons, CancellationToken cancellationToken) : IComparer<SortKey>
    {
        private long _comparisons;

        public int Compare(SortKey x, SortKey y)
        {
            if ((_comparisons & 0xFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_comparisons > 0 && (_comparisons & 0xFFFF) == 0 && progress is not null)
                {
                    var value = 700 + (int)Math.Min(300, _comparisons * 300 / maximumComparisons);
                    progress.Report(new(value, AppI18n.T("app.status.sorting", _comparisons)));
                }
            }

            _comparisons++;
            var comparison = x.Text is not null
                ? StringComparer.OrdinalIgnoreCase.Compare(x.Text, y.Text)
                : x.Number.CompareTo(y.Number);
            if (comparison != 0) return reverse ? -comparison : comparison;
            return x.Ordinal.CompareTo(y.Ordinal);
        }
    }

    private async void OnAssetListColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (_visibleRows.Count == 0 || _closing)
        {
            return;
        }

        if (e.Column == _sortColumn)
        {
            _sortReverse = !_sortReverse;
        }
        else
        {
            _sortColumn = e.Column;
            _sortReverse = false;
        }

        _filterTimer.Stop();
        await ApplyFilterAsync();
    }

    private void PopulateTypeFilters(IReadOnlyList<(int ClassId, string TypeName, int Count)> types)
    {
        _allTypes = types.ToArray();
        _selectedTypes.Clear();
        RebuildTypeFilterMenu();
    }

    private void RebuildTypeFilterMenu()
    {
        foreach (var item in _typeMenuItems.Values)
        {
            item.Dispose();
        }

        _typeMenuItems.Clear();
        if (!_showAllTypes)
        {
            _selectedTypes.RemoveWhere(classId => !_typeSupport.IsSupported(classId));
        }
        _allTypesItem.Checked = _selectedTypes.Count == 0;
        _filterTypeMenu.DropDownItems.Clear();
        _filterTypeMenu.DropDownItems.Add(_allTypesItem);
        foreach (var type in _allTypes)
        {
            if (!_showAllTypes && !_typeSupport.IsSupported(type.ClassId)) continue;
            var item = new ToolStripMenuItem(type.TypeName)
            {
                CheckOnClick = true,
                Tag = type.ClassId,
                Checked = _selectedTypes.Contains(type.ClassId),
            };
            item.CheckedChanged += OnTypeItemChanged;
            _typeMenuItems.Add(type.ClassId, item);
            _filterTypeMenu.DropDownItems.Add(item);
        }
    }

    private void PopulateClasses(IReadOnlyList<AssetClassGroup> groups)
    {
        _classesListView.BeginUpdate();
        try
        {
            _classesListView.Items.Clear();
            _classesListView.Groups.Clear();
            foreach (var prepared in groups)
            {
                var group = new ListViewGroup(prepared.UnityVersion);
                _classesListView.Groups.Add(group);
                foreach (var row in prepared.Rows)
                {
                    var item = new ListViewItem(row.Type.ClassId.ToString(CultureInfo.InvariantCulture))
                    {
                        Tag = row,
                    };
                    item.SubItems.Add(ClassIdNames.GetName(row.Type.ClassId));
                    item.SubItems.Add(row.Type.Type is null ? AppI18n.T("common.no") : AppI18n.T("common.yes"));
                    _classesListView.Items.Add(item);
                    item.Group = group;
                }
            }
        }
        finally
        {
            _classesListView.EndUpdate();
        }
    }

    private void OnClassSelectionChanged(object? sender, ListViewItemSelectionChangedEventArgs e)
    {
        if (!e.IsSelected || e.Item?.Tag is not AssetClassRow row)
        {
            return;
        }

        CancelPreview();
        _lastSelectedEntry = null;
        _previewCts = new();
        ShowPreviewMessage(AppI18n.T("app.preview.loadingClass"));
        TrackPresentation(LoadClassAsync(row, _previewGeneration, _previewCts.Token));
    }

    private async Task LoadClassAsync(AssetClassRow row, int generation, CancellationToken cancellationToken)
    {
        if (_previewService is not { } service) return;
        var settings = _settings.Snapshot();
        try
        {
            var content = await _previewWork.Run(token => service.CreateType(row.File, row.Type, settings, token), cancellationToken);
            if (_closing || IsDisposed || generation != _previewGeneration) { content.Dispose(); return; }
            _rightTabs.SelectedTab = _previewPage;
            ApplyPreview(content);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { if (!_closing && !IsDisposed) ShowPreviewMessage(ex.Message); }
        finally
        {
            // Mirrors the asset-preview path: the class preview owns this source only until it ends.
            if (!IsDisposed && generation == _previewGeneration)
            {
                _previewCts?.Dispose();
                _previewCts = null;
            }
        }
    }

    private async void OnLeftTabChanged(object? sender, EventArgs e)
    {
        if (_leftTabs.SelectedTab == _assetListPage)
        {
            if (_lastSelectedEntry is not null)
            {
                ShowPreview(_lastSelectedEntry);
            }
        }
        else if (_leftTabs.SelectedTab == _hierarchyPage)
        {
            await EnsureHierarchyAsync();
        }
    }

    private async Task EnsureHierarchyAsync()
    {
        if (_hierarchyBuilt || _session is null || _catalog is null || _closing)
        {
            return;
        }

        _hierarchyBuilt = true;
        _hierarchyCts?.Cancel();
        _hierarchyCts?.Dispose();
        _hierarchyCts = new CancellationTokenSource();
        var token = _hierarchyCts.Token;
        var session = _session;
        var catalog = _catalog;
        var generation = ++_hierarchyGeneration;
        var degree = _settings.MaxDegreeOfParallelism == -1
            ? Environment.ProcessorCount : _settings.MaxDegreeOfParallelism;
        _hierarchyOverlay.CancelText = AppI18n.T("common.cancel");
        _hierarchyOverlay.CancelEnabled = true;
        _hierarchyOverlay.ProgressValue = 0;
        _hierarchyOverlay.LabelText = AppI18n.T("app.hierarchy.building");
        // Show the overlay before starting the worker. Posting progress first can otherwise
        // delay the overlay behind thousands of queued UI callbacks.
        ShowHierarchyOverlay(generation);

        var progressActive = true;
        IProgress<HierarchyBuildProgress> progress = new Progress<HierarchyBuildProgress>(value =>
        {
            if (!progressActive || _closing || IsDisposed || generation != _hierarchyGeneration) return;
            var (bar, text) = MapHierarchyProgress(value);
            // Parallel workers can publish ranges out of order; neither the bar nor its text
            // may regress because of delivery order. Hierarchy progress never writes the
            // shared status label; the overlay is the only loading prompt.
            var current = _hierarchyOverlay.ProgressValue;
            if (bar >= current)
            {
                _hierarchyOverlay.LabelText = text;
            }

            _hierarchyOverlay.ProgressValue = Math.Max(current, bar);
        });

        var built = false;
        try
        {
            var plan = await _previewWork.Run(workerToken =>
                SceneHierarchy.BuildPlan(catalog, degree, progress, session.Diagnostics, session.Cache,
                    workerToken), token).ConfigureAwait(true);
            if (token.IsCancellationRequested || !ReferenceEquals(_session, session) || _closing ||
                generation != _hierarchyGeneration)
            {
                // A cancel click can race the final completion callback. Keep the tab retryable
                // when the session itself is still alive.
                if (token.IsCancellationRequested && generation == _hierarchyGeneration &&
                    ReferenceEquals(_session, session) && !_closing && !IsDisposed)
                {
                    _statusLabel.Text = AppI18n.T("app.hierarchy.canceled");
                }

                return;
            }

            _hierarchyPlan = plan;
            _hierarchyOverlay.CancelEnabled = false;
            _hierarchyOverlay.ProgressValue = ProgressOverlay.ProgressMaximum;
            _hierarchyOverlay.LabelText = AppI18n.T("app.hierarchy.addingRoots", plan.Roots.Count);

            PopulateHierarchy(plan);
            _statusLabel.Text = AppI18n.T("app.hierarchy.ready", plan.Roots.Count, plan.NodeCount);
            ScheduleMemoryReclaim();
            built = true;
        }
        catch (OperationCanceledException)
        {
            if (generation == _hierarchyGeneration && !_closing && !IsDisposed)
                _statusLabel.Text = AppI18n.T("app.hierarchy.canceled");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Every failure (IOException included) must be recorded and must keep the tab retryable.
            session.Diagnostics.Error(AppI18n.T("app.diagnostics.hierarchyBuildFailed", ex.Message), exception: ex);
            if (generation == _hierarchyGeneration && !_closing && !IsDisposed)
                _statusLabel.Text = AppI18n.T("app.hierarchy.failed", ex.Message);
        }
        finally
        {
            // A build that did not finish leaves no plan; without this reset the tab would report
            // "still building" forever after a canceled or failed attempt.
            if (!built && generation == _hierarchyGeneration) _hierarchyBuilt = false;
            progressActive = false;
            HideHierarchyOverlay(generation);
        }
    }

    private void ShowHierarchyOverlay(int generation)
    {
        if (_closing || IsDisposed || generation != _hierarchyGeneration) return;
        _hierarchyOverlay.CancelEnabled = true;
        _hierarchyOverlay.ShowWithin(_hierarchyPage);
    }

    private void HideHierarchyOverlay(int generation)
    {
        if (IsDisposed || generation != _hierarchyGeneration) return;
        _hierarchyOverlay.HideOverlay();
        _hierarchyOverlay.CancelEnabled = true;
    }

    private void OnCancelHierarchyBuild(object? sender, EventArgs e)
    {
        if (_hierarchyCts is null) return;
        _hierarchyOverlay.LabelText = AppI18n.T("app.status.canceling");
        _hierarchyOverlay.CancelEnabled = false;
        _hierarchyCts.Cancel();
    }

    internal static (int Value, string Text) MapHierarchyProgress(HierarchyBuildProgress progress)
    {
        var total = Math.Max(1, progress.Total);
        var completed = Math.Clamp(progress.Completed, 0, total);
        var stageWidth = progress.Stage switch
        {
            HierarchyBuildStage.ReadingNodes => 850,
            HierarchyBuildStage.ResolvingParents => 70,
            HierarchyBuildStage.ResolvingChildren => 50,
            HierarchyBuildStage.BreakingCycles => 25,
            _ => 5,
        };
        var stageStart = progress.Stage switch
        {
            HierarchyBuildStage.ReadingNodes => 0,
            HierarchyBuildStage.ResolvingParents => 850,
            HierarchyBuildStage.ResolvingChildren => 920,
            HierarchyBuildStage.BreakingCycles => 970,
            _ => 995,
        };
        var value = stageStart + (int)((long)completed * stageWidth / total);
        var text = progress.Stage switch
        {
            HierarchyBuildStage.ReadingNodes => AppI18n.T("app.hierarchy.reading", completed, progress.Total),
            HierarchyBuildStage.ResolvingParents => AppI18n.T("app.hierarchy.parents", completed, progress.Total),
            HierarchyBuildStage.ResolvingChildren => AppI18n.T("app.hierarchy.children", completed, progress.Total),
            HierarchyBuildStage.BreakingCycles => AppI18n.T("app.hierarchy.cycles", completed, progress.Total),
            _ => AppI18n.T("app.hierarchy.preparing"),
        };
        return (value, text);
    }

    private void PopulateHierarchy(HierarchyPlan plan) => _sceneTreeView.SetRoots(plan.Roots);

    private async void OnTreeSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        e.Handled = true;
        var query = _treeSearch.Text.Trim();
        if (query.Length == 0)
        {
            return;
        }

        if (_hierarchyPlan is null)
        {
            _statusLabel.Text = _hierarchyBuilt
                ? AppI18n.T("app.hierarchy.stillBuilding") : AppI18n.T("app.error.openFirst");
            return;
        }

        var plan = _hierarchyPlan;
        _treeSearchCts?.Cancel(); _treeSearchCts?.Dispose(); _treeSearchCts = new();
        var token = _treeSearchCts.Token;
        try
        {
            var path = await _previewWork.Run(ct => HierarchySearch.FindPath(plan.Roots, query, ct), token);
            if (_closing || token.IsCancellationRequested || !ReferenceEquals(plan, _hierarchyPlan)) return;
            if (path.Length == 0 || !_sceneTreeView.SelectPath(path))
            {
                _statusLabel.Text = AppI18n.T("app.hierarchy.noMatch", query);
                return;
            }

            var match = path[^1];
            _statusLabel.Text = AppI18n.T("app.hierarchy.selected", match.Name, match.PathId);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { if (!_closing) _statusLabel.Text = AppI18n.T("app.hierarchy.searchFailed", ex.Message); }
    }

    private void OnCopySelectedName(object? sender, EventArgs e)
    {
        var entry = GetSelectedEntry();
        if (entry is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(entry.Name);
        }
        catch (ExternalException)
        {
        }
    }

    private void OnCopySelectedPathId(object? sender, EventArgs e)
    {
        var entry = GetSelectedEntry();
        if (entry is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(entry.PathId.ToString(CultureInfo.InvariantCulture));
        }
        catch (ExternalException)
        {
        }
    }

}


