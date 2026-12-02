using System.Globalization;
using UnityAssetExplorer.Core.Diagnostics;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.Games;

namespace UnityAssetExplorer.Map;

public sealed partial class MapMainForm : Form
{
    private readonly MapSettings _settings;
    private readonly MapLaunchOptions _launch;
    private MapReader? _reader;
    private MapQuery? _query;
    private MapObjectFilter _filter = new(null, null, null, null, 0, false);
    private CancellationTokenSource? _operation;
    private MapObjectRow? _selectedRow;
    private bool _busy;
    private bool _exportEnabled;

    private readonly bool _languageSelectionExact;
    private readonly IReadOnlyList<string> _languageWarnings;

    internal MapMainForm(MapLaunchOptions launch, MapSettings settings, bool languageSelectionExact,
        IReadOnlyList<string> languageWarnings)
    {
        _settings = settings;
        _launch = launch;
        _languageSelectionExact = languageSelectionExact;
        _languageWarnings = languageWarnings;
        BuildUi();
        Text = MapI18n.T("map.app.title");
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1500, 850);
        MinimumSize = new Size(900, 520);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AllowDrop = true;
        DragEnter += (_, eventArgs) =>
        {
            if (eventArgs.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                eventArgs.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, eventArgs) =>
        {
            if (eventArgs.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
                LoadMap(files[0]);
        };
        Shown += OnShown;
        FormClosing += OnFormClosing;
        UpdateActionState();
        if (_languageWarnings.Count > 0)
            _statusLabel.Text = string.Join(" | ", _languageWarnings);
        else if (!_languageSelectionExact)
            _statusLabel.Text = MapI18n.T("map.language.missing");
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var mainMax = _mainSplit.Width - 200 - _mainSplit.SplitterWidth;
        if (mainMax >= 200)
            _mainSplit.SplitterDistance = Math.Clamp(260, 200, mainMax);
        var rightMax = _rightSplit.Height - 180 - _rightSplit.SplitterWidth;
        if (rightMax >= 180)
            _rightSplit.SplitterDistance = Math.Clamp((int)(_rightSplit.Height * 0.62), 180, rightMax);
    }

    private void OnShown(object? sender, EventArgs e)
    {
        ShowLanguageStartupWarning();
        if (_launch.OpenRequested)
        {
            if (!string.IsNullOrWhiteSpace(_launch.OpenPath) && File.Exists(_launch.OpenPath))
                LoadMap(_launch.OpenPath);
            else
                OnOpenMap();
            return;
        }
        if (_launch.BuildRequested)
        {
            var root = _launch.BuildRoot;
            var output = _launch.BuildOutput;
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root) && !string.IsNullOrWhiteSpace(output))
            {
                var pluginId = _launch.BuildPlugin ?? "unity.standard";
                byte[]? unityCnKey = null;
                if (GamePluginRegistry.RequiresUnityCnKey(pluginId))
                {
                    var keyId = Guid.TryParse(_launch.UnityCnKeyId, out var explicitKey)
                        ? explicitKey : SelectedUnityCnKeyId;
                    MapUnityCnKeyStore.Load().TryGetKey(keyId, out unityCnKey, out _);
                }
                _ = StartBuildAsync(new MapBuildOptions(pluginId,
                    PluginName(_launch.BuildPlugin), Path.GetFullPath(root), Path.GetFullPath(output), unityCnKey));
            }
            else
            {
                OnBuildMap();
            }
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
            _operation?.Cancel();
            _statusLabel.Text = MapI18n.T("map.status.canceling");
            return;
        }
        _operation?.Cancel();
        _query?.Dispose();
        _query = null;
        _reader?.Dispose();
        _reader = null;
    }

    private void OnOpenMap()
    {
        if (_busy) return;
        using var dialog = new OpenFileDialog
        {
            Title = MapI18n.T("map.dialog.openMap"),
            Filter = MapI18n.T("map.filter.map"),
            CheckFileExists = true,
        };
        if (!string.IsNullOrWhiteSpace(_settings.LastMapPath))
            dialog.InitialDirectory = Path.GetDirectoryName(_settings.LastMapPath);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        LoadMap(dialog.FileName);
    }

    private void LoadMap(string path)
    {
        try
        {
            Cursor = Cursors.WaitCursor;
            _query?.Dispose();
            _query = null;
            _reader?.Dispose();
            var reader = new MapReader(path);
            _reader = reader;
            _settings.LastMapPath = path;
            MapSettingsStore.Save(_settings);
            _exportEnabled = GamePluginRegistry.IsImplemented(reader.Info.PluginId);
            PopulateTypes();
            PopulateSources();
            PopulateContainers();
            PopulateMapInfo();
            ReloadQuery();
            Text = MapI18n.T("map.title.file", Path.GetFileName(path));
            _statusLabel.Text = MapI18n.T("map.status.loaded",
                reader.Info.PluginName, reader.Info.PluginId, reader.Info.ObjectCount,
                reader.Info.Complete ? MapI18n.T("common.complete") : MapI18n.T("common.incomplete"),
                reader.Info.CreatedUtc);
            if (!_exportEnabled)
                MessageBox.Show(this,
                    MapI18n.T("map.error.pluginNotImplemented", reader.Info.PluginId),
                    MapI18n.T("map.dialog.plugin"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            _reader?.Dispose();
            _reader = null;
            _query?.Dispose();
            _query = null;
            MessageBox.Show(this, ex.Message, MapI18n.T("map.dialog.openMap"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Cursor = Cursors.Default;
            UpdateActionState();
        }
    }

    private void PopulateTypes()
    {
        _typeBox.Items.Clear();
        _typeBox.Items.Add(new TypeItem(null, MapI18n.T("map.type.all")));
        if (_reader is null) { _typeBox.SelectedIndex = 0; return; }
        foreach (var type in _reader.Types
                     .OrderBy(static type => type.TypeName, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(static type => type.ClassId))
            _typeBox.Items.Add(new TypeItem(type.ClassId, $"{type.TypeName} ({type.ObjectCount:N0})"));
        _typeBox.SelectedIndex = 0;
    }

    private void PopulateSources()
    {
        _sourceTree.BeginUpdate();
        try
        {
            _sourceTree.Nodes.Clear();
            var root = new TreeNode(MapI18n.T("map.tree.allSources")) { Tag = null };
            _sourceTree.Nodes.Add(root);
            if (_reader is null) return;
            foreach (var source in _reader.Sources)
            {
                var node = new TreeNode(source.RelativePath)
                {
                    Tag = source.Id,
                    ToolTipText = MapI18n.T("map.source.tooltip", source.RelativePath, source.Size,
                        Convert.ToHexString(source.Hash)),
                };
                root.Nodes.Add(node);
            }
            root.Expand();
        }
        finally
        {
            _sourceTree.EndUpdate();
        }
    }

    private void PopulateContainers()
    {
        _containerTree.BeginUpdate();
        try
        {
            _containerTree.Nodes.Clear();
            var root = new TreeNode(MapI18n.T("map.tree.allContainers")) { Tag = null };
            _containerTree.Nodes.Add(root);
            if (_reader is null) return;
            var byPath = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var container in _reader.GetContainers())
            {
                var parent = root;
                var prefix = string.Empty;
                var segments = container.Path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
                foreach (var segment in segments)
                {
                    prefix = prefix.Length == 0 ? segment : prefix + "/" + segment;
                    if (!byPath.TryGetValue(prefix, out var node))
                    {
                        node = new TreeNode(segment) { Tag = prefix };
                        parent.Nodes.Add(node);
                        byPath.Add(prefix, node);
                    }
                    parent = node;
                }
                parent.ToolTipText = MapI18n.T("map.container.tooltip",
                    container.Path, container.ObjectCount, container.TotalSize);
            }
            root.Expand();
        }
        finally
        {
            _containerTree.EndUpdate();
        }
    }

    private void PopulateMapInfo()
    {
        _mapInfoList.BeginUpdate();
        try
        {
            _mapInfoList.Items.Clear();
            if (_reader is null) return;
            var info = _reader.Info;
            AddInfo(MapI18n.T("map.info.mapFile"), _settings.LastMapPath ?? string.Empty);
            AddInfo(MapI18n.T("map.info.formatVersion"), info.FormatVersion.ToString(CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.gamePlugin"), $"{info.PluginName} [{info.PluginId}]");
            AddInfo(MapI18n.T("map.info.created"), info.CreatedUtc);
            AddInfo(MapI18n.T("map.info.complete"), info.Complete ? MapI18n.T("common.yes") : MapI18n.T("common.noIncomplete"));
            AddInfo(MapI18n.T("map.info.rootPath"), _reader.RootPath);
            AddInfo(MapI18n.T("map.info.sources"), info.SourceCount.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.units"), info.UnitCount.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.files"), info.FileCount.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.objects"), info.ObjectCount.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.references"), info.ReferenceCount.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.errors"), info.ErrorCount.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.warnings"), info.WarningCount.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.sourceBytes"), info.TotalSourceBytes.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.objectBytes"), info.TotalObjectBytes.ToString("N0", CultureInfo.InvariantCulture));
            AddInfo(MapI18n.T("map.info.hash"), info.HashAlgorithm);
        }
        finally
        {
            _mapInfoList.EndUpdate();
        }
    }

    private void AddInfo(string field, string value)
        => _mapInfoList.Items.Add(new ListViewItem([field, value]));

    private void OnSourceSelected()
    {
        if (_busy) return;
        var tag = _sourceTree.SelectedNode?.Tag;
        _filter = _filter with { SourceId = tag is long id ? id : null };
        ReloadQuery();
    }

    private void OnContainerSelected()
    {
        if (_busy) return;
        var tag = _containerTree.SelectedNode?.Tag;
        _filter = _filter with { ContainerPrefix = tag as string };
        ReloadQuery();
    }

    private void ReloadQuery()
    {
        if (_reader is null) return;
        _query?.Dispose();
        _query = null;
        _selectedRow = null;
        var type = _typeBox.SelectedItem as TypeItem;
        var filter = _filter with
        {
            Name = string.IsNullOrWhiteSpace(_searchBox.Text) ? null : _searchBox.Text,
            ClassId = type?.ClassId,
        };
        try
        {
            _query = _reader.CreateQuery(filter);
            _objectList.VirtualListSize = _query.Count;
            _objectList.Invalidate();
            _statusLabel.Text = string.IsNullOrWhiteSpace(filter.Name)
                ? MapI18n.T("map.status.objects", _query.Count)
                : MapI18n.T("map.status.objectsMatching", _query.Count, filter.Name);
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex)
        {
            _statusLabel.Text = MapI18n.T("map.status.searchFailed", ex.Message);
            _objectList.VirtualListSize = 0;
        }
        ClearDetails();
        UpdateActionState();
    }

    private void OnRetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        if (_query is null || (uint)e.ItemIndex >= (uint)_query.Count)
        {
            e.Item = new ListViewItem(string.Empty);
            return;
        }
        var row = _query.GetRow(e.ItemIndex);
        e.Item = new ListViewItem(row.DisplayName)
        {
            Tag = row,
        };
        e.Item.SubItems.Add(row.TypeName);
        e.Item.SubItems.Add(row.ContainerPath ?? string.Empty);
        e.Item.SubItems.Add(row.SourcePath);
        e.Item.SubItems.Add(row.PathId.ToString(CultureInfo.InvariantCulture));
        e.Item.SubItems.Add(row.DataSize.ToString("N0", CultureInfo.InvariantCulture));
        e.Item.SubItems.Add(Convert.ToHexString(row.Hash));
    }

    private void OnObjectSelectionChanged()
    {
        _selectionLabel.Text = _objectList.SelectedIndices.Count == 0
            ? string.Empty
            : MapI18n.T("map.status.selectedCount", _objectList.SelectedIndices.Count);
        UpdateActionState();
        if (_query is null || _objectList.SelectedIndices.Count != 1)
        {
            ClearDetails();
            return;
        }
        var index = _objectList.SelectedIndices[0];
        if ((uint)index >= (uint)_query.Count) return;
        _selectedRow = _query.GetRow(index);
        ShowDetails(_selectedRow);
    }

    private void ShowDetails(MapObjectRow row)
    {
        _detailList.BeginUpdate();
        try
        {
            _detailList.Items.Clear();
            AddDetail(MapI18n.T("common.name"), row.DisplayName);
            AddDetail(MapI18n.T("common.type"), $"{row.TypeName} [{row.ClassId}]");
            AddDetail(MapI18n.T("common.pathId"), row.PathId.ToString(CultureInfo.InvariantCulture));
            AddDetail(MapI18n.T("common.container"), row.ContainerPath ?? string.Empty);
            AddDetail(MapI18n.T("common.source"), row.SourcePath);
            AddDetail(MapI18n.T("map.detail.sourceRange"), $"0x{row.SourceOffset:X} + 0x{row.SourceLength:X}");
            AddDetail(MapI18n.T("map.detail.node"), row.NodePath ?? string.Empty);
            AddDetail(MapI18n.T("map.detail.nodeRange"), $"0x{row.NodeOffset:X} + 0x{row.NodeSize:X}");
            AddDetail(MapI18n.T("map.detail.objectRange"), $"0x{row.DataOffset:X} + 0x{row.DataSize:X}");
            AddDetail(MapI18n.T("map.detail.sha256"), row.HashHex);
            AddDetail(MapI18n.T("map.detail.exportable"), row.Exportable ? MapI18n.T("common.yes") : MapI18n.T("common.no"));
        }
        finally
        {
            _detailList.EndUpdate();
        }

        _dependencyList.BeginUpdate();
        _referencedByList.BeginUpdate();
        try
        {
            _dependencyList.Items.Clear();
            _referencedByList.Items.Clear();
            if (_reader is null) return;
            FillReferences(_dependencyList, _reader.GetReferences(row.Id, reverse: false));
            FillReferences(_referencedByList, _reader.GetReferences(row.Id, reverse: true));
        }
        finally
        {
            _dependencyList.EndUpdate();
            _referencedByList.EndUpdate();
        }
    }

    private static void FillReferences(ListView list, IReadOnlyList<MapReferenceRow> references)
    {
        foreach (var reference in references)
        {
            var item = new ListViewItem(reference.Relation)
            {
                Tag = reference.TargetObjectId,
            };
            item.SubItems.Add(reference.TargetName);
            item.SubItems.Add(reference.TargetType);
            item.SubItems.Add(reference.TargetContainer ?? string.Empty);
            item.SubItems.Add(reference.Resolved ? MapI18n.T("common.yes") : MapI18n.T("common.unresolved"));
            list.Items.Add(item);
        }
    }

    private void AddDetail(string field, string value)
        => _detailList.Items.Add(new ListViewItem([field, value]));

    private void ClearDetails()
    {
        _selectedRow = null;
        _detailList.Items.Clear();
        _dependencyList.Items.Clear();
        _referencedByList.Items.Clear();
    }

    private void OnObjectColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (e.Column == 6) return;
        if (_filter.SortColumn == e.Column) _filter = _filter with { SortDescending = !_filter.SortDescending };
        else _filter = _filter with { SortColumn = e.Column, SortDescending = false };
        ReloadQuery();
    }

    private void OnLocateSources()
    {
        if (_busy || _reader is null) return;
        using var dialog = new FolderBrowserDialog
        {
            ShowNewFolderButton = false,
        };
        if (Directory.Exists(_reader.RootPath)) dialog.SelectedPath = _reader.RootPath;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _reader.RootPath = dialog.SelectedPath;
        _statusLabel.Text = MapI18n.T("map.status.sourceRoot", dialog.SelectedPath);
        PopulateMapInfo();
        ReloadQuery();
    }

    private async void OnValidateSources()
    {
        if (_busy || _reader is null) return;
        var reader = _reader;
        var sources = reader.Sources;
        var token = BeginOperation(indeterminate: false);
        _progressBar.Maximum = Math.Max(1, sources.Count);
        _progressBar.Value = 0;
        _progressLabel.Text = MapI18n.T("map.status.validatingSources");
        var progress = new Progress<int>(value =>
        {
            if (IsDisposed) return;
            _progressBar.Value = Math.Clamp(value, 0, Math.Max(1, sources.Count));
            _progressLabel.Text = MapI18n.T("map.status.validatingSourcesCount", value, sources.Count);
        });
        IProgress<int> progressReporter = progress;
        try
        {
            var result = await Task.Run(() =>
            {
                var missing = new List<string>();
                var changed = new List<string>();
                for (var i = 0; i < sources.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var source = sources[i];
                    var path = reader.ResolveSourcePath(source);
                    if (path is null) missing.Add(source.RelativePath);
                    else if (new FileInfo(path).Length != source.Size) changed.Add(source.RelativePath);
                    if ((i & 127) == 0) progressReporter.Report(i);
                }
                progressReporter.Report(sources.Count);
                return (missing, changed);
            }, token).ConfigureAwait(true);
            _statusLabel.Text = MapI18n.T("map.status.sourceValidation",
                sources.Count - result.missing.Count - result.changed.Count,
                result.missing.Count, result.changed.Count);
            if (result.missing.Count > 0 || result.changed.Count > 0)
            {
                MessageBox.Show(this,
                    MapI18n.T("map.dialog.sourceValidation", result.missing.Count, result.changed.Count),
                    MapI18n.T("map.dialog.validateSources"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (OperationCanceledException) { _statusLabel.Text = MapI18n.T("map.status.sourceValidationCanceled"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, MapI18n.T("map.dialog.validateSources"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLabel.Text = MapI18n.T("map.status.sourceValidationFailed");
        }
        finally { EndOperation(); }
    }

    private async void OnBuildMap()
    {
        if (_busy) return;
        using var dialog = new BuildMapDialog(_settings.LastBuildRoot, null, _settings.LastPluginId, SelectedUnityCnKeyId);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Request is null) return;
        await StartBuildAsync(dialog.Request).ConfigureAwait(true);
    }

    private async void OnRebuildMap()
    {
        if (_busy) return;
        if (_reader is null || string.IsNullOrWhiteSpace(_settings.LastMapPath) ||
            !File.Exists(_settings.LastMapPath))
        {
            MessageBox.Show(this, MapI18n.T("map.error.openBaseMapFirst"), MapI18n.T("map.dialog.rebuildMap"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var initialRoot = Directory.Exists(_reader.RootPath) ? _reader.RootPath : _settings.LastBuildRoot;
        MapBuildOptions request;
        using (var dialog = new RebuildMapDialog(_reader.Info, _settings.LastMapPath,
                   initialRoot, null, SelectedUnityCnKeyId))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Request is not { } selected) return;
            request = selected;
        }
        await StartBuildAsync(request).ConfigureAwait(true);
    }

    private void OnDiffMaps()
    {
        if (_busy) return;
        var oldPath = _reader is not null ? _settings.LastMapPath : _settings.LastDiffOldPath;
        if (string.IsNullOrWhiteSpace(oldPath) || !File.Exists(oldPath)) oldPath = _settings.LastMapPath;
        using var dialog = new MapDiffDialog(oldPath, _settings.LastDiffNewPath);
        dialog.ShowDialog(this);
        if (!string.IsNullOrWhiteSpace(dialog.OldPath)) _settings.LastDiffOldPath = dialog.OldPath;
        if (!string.IsNullOrWhiteSpace(dialog.NewPath)) _settings.LastDiffNewPath = dialog.NewPath;
        MapSettingsStore.Save(_settings);
    }

    private Guid SelectedUnityCnKeyId
        => Guid.TryParse(_settings.UnityCnKeyId, out var id) ? id : Guid.Empty;

    private void OnSelectUnityCnKey()
    {
        if (_busy) return;
        using var dialog = new UnityCnKeyPickerDialog(SelectedUnityCnKeyId);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _settings.UnityCnKeyId = dialog.SelectedKeyId.ToString("D");
        MapSettingsStore.Save(_settings);
        _statusLabel.Text = MapI18n.T("map.status.keySelected",
            MapUnityCnKeyStore.Load().DisplayName(dialog.SelectedKeyId));
    }

    private byte[]? EnsureUnityCnKey()
    {
        var store = MapUnityCnKeyStore.Load();
        if (store.TryGetKey(SelectedUnityCnKeyId, out var key, out _)) return key;
        MessageBox.Show(this,
            MapI18n.T("map.error.keyRequired"),
            MapI18n.T("map.dialog.key"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        using var dialog = new UnityCnKeyPickerDialog(SelectedUnityCnKeyId);
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        _settings.UnityCnKeyId = dialog.SelectedKeyId.ToString("D");
        MapSettingsStore.Save(_settings);
        return MapUnityCnKeyStore.Load().TryGetKey(dialog.SelectedKeyId, out key, out var error) ? key : null;
    }

    private async Task StartBuildAsync(MapBuildOptions request)
    {
        _settings.LastBuildRoot = request.RootPath;
        if (request.BaseMapPath is null) _settings.LastPluginId = request.PluginId;
        MapSettingsStore.Save(_settings);
        var token = BeginOperation(indeterminate: false);
        _progressBar.Maximum = 1;
        _progressBar.Value = 0;
        _progressLabel.Text = MapI18n.T("map.status.building");
        try
        {
            var progress = new Progress<MapBuildProgress>(value =>
            {
                if (IsDisposed) return;
                _progressBar.Maximum = Math.Max(1, value.Total);
                _progressBar.Value = Math.Clamp(value.Completed, 0, Math.Max(1, value.Total));
                _progressLabel.Text = value.Current is null
                    ? value.Stage
                    : $"{value.Stage} · {value.Current}";
            });
            await Task.Run(() => MapBuilder.Build(request, progress, token), token).ConfigureAwait(true);
            _statusLabel.Text = MapI18n.T("map.status.built", request.OutputPath);
            LoadMap(request.OutputPath);
        }
        catch (OperationCanceledException) { _statusLabel.Text = MapI18n.T("map.status.buildCanceled"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            MessageBox.Show(this, ex.Message, MapI18n.T("map.dialog.buildMap"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLabel.Text = MapI18n.T("map.status.buildFailed");
        }
        finally { EndOperation(); }
    }

    private void OnExportSelected() => ExportSelected(includeDependencies: false);

    private void OnExportSelectedWithDependencies() => ExportSelected(includeDependencies: true);

    private async void ExportSelected(bool includeDependencies)
    {
        if (_busy || _reader is null || _query is null || !_exportEnabled) return;
        var selected = _objectList.SelectedIndices.Cast<int>()
            .Where(index => index >= 0 && index < _query.Count)
            .Select(index => _query.GetRow(index))
            .ToArray();
        if (selected.Length == 0)
        {
            _statusLabel.Text = MapI18n.T("map.status.selectObjects");
            return;
        }
        byte[]? unityCnKey = null;
        if (GamePluginRegistry.RequiresUnityCnKey(_reader.Info.PluginId))
        {
            unityCnKey = EnsureUnityCnKey();
            if (unityCnKey is null)
            {
                _statusLabel.Text = MapI18n.T("map.status.keyRequired");
                return;
            }
        }
        using var dialog = new ExportMapDialog(selected.Length, _settings.LastExportDirectory, _settings);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Options is null) return;
        var options = dialog.Options with { UnityCnKey = unityCnKey };
        _settings.LastExportDirectory = options.OutputDirectory;
        _settings.MaxDegreeOfParallelism = options.MaxDegreeOfParallelism;
        MapSettingsStore.Save(_settings);

        var token = BeginOperation(indeterminate: false);
        _progressBar.Maximum = Math.Max(1, selected.Length);
        _progressBar.Value = 0;
        _progressLabel.Text = MapI18n.T("map.status.exporting");
        try
        {
            var progress = new Progress<AssetExportProgress>(value =>
            {
                if (IsDisposed) return;
                _progressBar.Maximum = Math.Max(1, value.Total);
                _progressBar.Value = Math.Clamp(value.Completed, 0, Math.Max(1, value.Total));
                var stage = value.Stage == AssetExportStage.Planning
                    ? MapI18n.T("map.export.stage.planning")
                    : MapI18n.T("map.export.stage.exporting");
                _progressLabel.Text = value.Current is null
                    ? stage
                    : $"{stage} · {value.Current.TypeName} · {value.Current.Name}";
            });
            var summary = await Task.Run(() => MapExporter.Export(_reader, selected, options, progress, token), token).ConfigureAwait(true);
            _statusLabel.Text = MapI18n.T("map.status.exportDone",
                summary.Written, summary.Duplicates, summary.Skipped, summary.Failed);
            if (summary.Failed > 0)
                MessageBox.Show(this, MapI18n.T("map.dialog.exportFailedCount", summary.Failed),
                    MapI18n.T("map.dialog.exportMap"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (OperationCanceledException) { _statusLabel.Text = MapI18n.T("map.status.exportCanceled"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or OverflowException or FileNotFoundException)
        {
            MessageBox.Show(this, ex.Message, MapI18n.T("map.dialog.exportMap"),
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLabel.Text = MapI18n.T("map.status.exportFailed");
        }
        finally { EndOperation(); }
    }

    private CancellationToken BeginOperation(bool indeterminate)
    {
        _operation?.Cancel();
        _operation?.Dispose();
        _operation = new CancellationTokenSource();
        _busy = true;
        _progressPanel.Visible = true;
        _progressBar.Style = indeterminate ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
        if (indeterminate)
        {
            _progressBar.MarqueeAnimationSpeed = 30;
        }
        else
        {
            _progressBar.MarqueeAnimationSpeed = 0;
        }
        _cancelButton.Visible = true;
        UpdateActionState();
        return _operation.Token;
    }

    private void EndOperation()
    {
        var operation = _operation;
        _operation = null;
        operation?.Dispose();
        _busy = false;
        _progressPanel.Visible = false;
        _cancelButton.Visible = false;
        _progressBar.MarqueeAnimationSpeed = 0;
        _progressLabel.Text = string.Empty;
        UpdateActionState();
    }

    private void UpdateActionState()
    {
        var ready = !_busy && _reader is not null;
        _openButton.Enabled = !_busy;
        _buildButton.Enabled = !_busy;
        _locateButton.Enabled = ready;
        _exportButton.Enabled = ready && _exportEnabled && _objectList.SelectedIndices.Count > 0;
        _exportDependenciesButton.Enabled = ready && _exportEnabled && _objectList.SelectedIndices.Count > 0;
        _searchBox.Enabled = ready;
        _typeBox.Enabled = ready;
        _objectList.Enabled = ready;
        _detailsTabs.Enabled = ready;
        _menu.Enabled = !_busy;
    }

    private static string PluginName(string? pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)) return MapI18n.T("map.plugin.standard");
        foreach (var descriptor in GamePluginRegistry.Descriptors)
            if (string.Equals(descriptor.Id, pluginId, StringComparison.Ordinal)) return descriptor.DisplayName;
        return pluginId;
    }

    private sealed record TypeItem(int? ClassId, string Text)
    {
        public override string ToString() => Text;
    }
}
