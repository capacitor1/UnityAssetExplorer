using System.Globalization;
using Microsoft.Data.Sqlite;

namespace UnityAssetExplorer.Map;

internal sealed class MapDiffDialog : Form
{
    private readonly TextBox _oldPath = new() { Dock = DockStyle.Fill };
    private readonly TextBox _newPath = new() { Dock = DockStyle.Fill };
    private readonly Button _oldBrowse = new() { Text = MapI18n.T("common.browse"), AutoSize = true };
    private readonly Button _newBrowse = new() { Text = MapI18n.T("common.browse"), AutoSize = true };
    private readonly Button _compare = new() { Text = MapI18n.T("map.diff.compare"), AutoSize = true };
    private readonly Button _close = new() { Text = MapI18n.T("common.close"), AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly Label _status = new()
    {
        AutoSize = true,
        Text = MapI18n.T("map.diff.legend"),
    };
    private readonly ProgressBar _progress = new()
    {
        Style = ProgressBarStyle.Marquee,
        MarqueeAnimationSpeed = 0,
        Size = new Size(160, 16),
        Visible = false,
    };
    private readonly TabControl _tabs = new()
    {
        Dock = DockStyle.Fill,
        Padding = new Point(17, 3),
        SizeMode = TabSizeMode.Fixed,
    };
    private readonly ListView _summaryList = DetailsView();
    private readonly ListView _objectList = VirtualView();
    private readonly ListView _objectDetail = DetailsView();
    private readonly ListView _sourceList = VirtualView();
    private readonly ListView _typeList = VirtualView();
    private readonly ListView _containerList = VirtualView();
    private readonly ComboBox _objectFilter = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 140,
    };
    private readonly TextBox _objectSearch = new() { Width = 360 };
    private readonly Label _objectCount = new() { AutoSize = true, Text = MapI18n.T("map.diff.objectsCount", 0) };
    private readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 250 };
    private readonly VirtualList<MapDiffObjectRow> _objectRows;
    private readonly VirtualList<MapDiffSourceRow> _sourceRows;
    private readonly VirtualList<MapDiffTypeRow> _typeRows;
    private readonly VirtualList<MapDiffContainerRow> _containerRows;
    private MapDiffReader? _diff;
    private MapDiffObjectQuery? _objectQuery;
    private CancellationTokenSource? _operation;
    private bool _closing;

    public MapDiffDialog(string? initialOldPath, string? initialNewPath)
    {
        Text = MapI18n.T("map.dialog.diff");
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(1480, 840);
        MinimumSize = new Size(960, 560);
        ShowInTaskbar = false;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        _objectRows = new VirtualList<MapDiffObjectRow>(_objectList, CreateObjectItem);
        _sourceRows = new VirtualList<MapDiffSourceRow>(_sourceList, CreateSourceItem);
        _typeRows = new VirtualList<MapDiffTypeRow>(_typeList, CreateTypeItem);
        _containerRows = new VirtualList<MapDiffContainerRow>(_containerList, CreateContainerItem);

        if (!string.IsNullOrWhiteSpace(initialOldPath)) _oldPath.Text = initialOldPath;
        if (!string.IsNullOrWhiteSpace(initialNewPath)) _newPath.Text = initialNewPath;

        BuildUi();
        FormClosing += (_, _) =>
        {
            _closing = true;
            _operation?.Cancel();
            _searchTimer.Stop();
            _searchTimer.Dispose();
            // Detach virtual rows before disposing the paged query: ListView asks for the last
            // visible row again while its window handle is being destroyed.
            _objectRows.Clear();
            _sourceRows.Clear();
            _typeRows.Clear();
            _containerRows.Clear();
            _objectQuery?.Dispose();
            _objectQuery = null;
            _diff?.Dispose();
            _diff = null;
        };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ReloadObjectQuery(); };
        _objectSearch.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        _objectFilter.SelectedIndexChanged += (_, _) => ReloadObjectQuery();
        _objectList.SelectedIndexChanged += (_, _) => ShowObjectDetails();
        _compare.Click += async (_, _) => await CompareAsync().ConfigureAwait(true);
        _oldBrowse.Click += (_, _) => BrowseInto(_oldPath);
        _newBrowse.Click += (_, _) => BrowseInto(_newPath);
        _close.Click += (_, _) => Close();
        CancelButton = _close;
        UpdateActionState();
    }

    public string? OldPath { get; private set; }
    public string? NewPath { get; private set; }

    private void BuildUi()
    {
        SuspendLayout();
        var top = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 3,
            Padding = new Padding(8),
        };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        top.Controls.Add(new Label { Text = MapI18n.T("map.diff.oldMap"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        top.Controls.Add(_oldPath, 1, 0);
        top.Controls.Add(_oldBrowse, 2, 0);
        top.Controls.Add(new Label { Text = MapI18n.T("map.diff.newMap"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 1);
        top.Controls.Add(_newPath, 1, 1);
        top.Controls.Add(_newBrowse, 2, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
        };
        buttons.Controls.Add(_close);
        buttons.Controls.Add(_compare);
        top.Controls.Add(buttons, 0, 2);
        top.SetColumnSpan(buttons, 3);

        var statusPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };
        statusPanel.Controls.Add(_progress);
        statusPanel.Controls.Add(_status);
        top.Controls.Add(statusPanel, 0, 3);
        top.SetColumnSpan(statusPanel, 3);

        BuildSummaryTab();
        BuildObjectTab();
        BuildSourceTab();
        BuildTypeTab();
        BuildContainerTab();

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(top, 0, 0);
        root.Controls.Add(_tabs, 0, 1);
        Controls.Add(root);
        ResumeLayout(true);
    }

    private void BuildSummaryTab()
    {
        _summaryList.Columns.AddRange([
            new ColumnHeader { Text = MapI18n.T("common.field"), Width = 260 },
            new ColumnHeader { Text = MapI18n.T("map.diff.oldMap"), Width = 520 },
            new ColumnHeader { Text = MapI18n.T("map.diff.newMap"), Width = 520 },
        ]);
        var page = new TabPage(MapI18n.T("map.diff.summary"));
        page.Controls.Add(_summaryList);
        _tabs.TabPages.Add(page);
    }

    private void BuildObjectTab()
    {
        _objectList.Columns.AddRange([
            new ColumnHeader { Text = MapI18n.T("common.status"), Width = 80 },
            new ColumnHeader { Text = MapI18n.T("common.name"), Width = 260 },
            new ColumnHeader { Text = MapI18n.T("common.type"), Width = 120 },
            new ColumnHeader { Text = MapI18n.T("common.container"), Width = 300 },
            new ColumnHeader { Text = MapI18n.T("common.source"), Width = 210 },
            new ColumnHeader { Text = MapI18n.T("common.pathId"), Width = 105 },
            new ColumnHeader { Text = MapI18n.T("common.oldSize"), Width = 90, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("common.newSize"), Width = 90, TextAlign = HorizontalAlignment.Right },
        ]);
        _objectDetail.Columns.AddRange([
            new ColumnHeader { Text = MapI18n.T("common.field"), Width = 170 },
            new ColumnHeader { Text = MapI18n.T("common.old"), Width = 620 },
            new ColumnHeader { Text = MapI18n.T("common.new"), Width = 620 },
        ]);

        _objectFilter.Items.Add(new ObjectFilterItem(null, MapI18n.T("map.diff.allChanges")));
        _objectFilter.Items.Add(new ObjectFilterItem(MapDiffStatus.Added, MapDiffStatusText.Get(MapDiffStatus.Added)));
        _objectFilter.Items.Add(new ObjectFilterItem(MapDiffStatus.Removed, MapDiffStatusText.Get(MapDiffStatus.Removed)));
        _objectFilter.Items.Add(new ObjectFilterItem(MapDiffStatus.Changed, MapDiffStatusText.Get(MapDiffStatus.Changed)));
        _objectFilter.SelectedIndex = 0;

        var filters = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };
        filters.Controls.Add(new Label { Text = MapI18n.T("map.diff.show"), AutoSize = true, Anchor = AnchorStyles.Left });
        filters.Controls.Add(_objectFilter);
        filters.Controls.Add(new Label { Text = MapI18n.T("common.search"), AutoSize = true, Anchor = AnchorStyles.Left });
        filters.Controls.Add(_objectSearch);
        filters.Controls.Add(_objectCount);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BorderStyle = BorderStyle.FixedSingle,
            TabStop = false,
        };
        split.Panel1.Controls.Add(_objectList);
        split.Panel2.Controls.Add(_objectDetail);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(filters, 0, 0);
        layout.Controls.Add(split, 0, 1);

        var page = new TabPage(MapI18n.T("map.diff.objects"));
        page.Controls.Add(layout);
        _tabs.TabPages.Add(page);
    }

    private void BuildSourceTab()
    {
        _sourceList.Columns.AddRange([
            new ColumnHeader { Text = MapI18n.T("common.status"), Width = 80 },
            new ColumnHeader { Text = MapI18n.T("common.source"), Width = 380 },
            new ColumnHeader { Text = MapI18n.T("common.oldSize"), Width = 110, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("common.newSize"), Width = 110, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("map.diff.oldState"), Width = 100 },
            new ColumnHeader { Text = MapI18n.T("map.diff.newState"), Width = 100 },
            new ColumnHeader { Text = MapI18n.T("map.diff.oldHash"), Width = 520 },
            new ColumnHeader { Text = MapI18n.T("map.diff.newHash"), Width = 520 },
        ]);
        var page = new TabPage(MapI18n.T("map.diff.sources"));
        page.Controls.Add(_sourceList);
        _tabs.TabPages.Add(page);
    }

    private void BuildTypeTab()
    {
        _typeList.Columns.AddRange([
            new ColumnHeader { Text = MapI18n.T("common.status"), Width = 80 },
            new ColumnHeader { Text = MapI18n.T("common.type"), Width = 300 },
            new ColumnHeader { Text = MapI18n.T("common.classId"), Width = 100 },
            new ColumnHeader { Text = MapI18n.T("map.diff.oldCount"), Width = 120, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("map.diff.newCount"), Width = 120, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("map.diff.oldBytes"), Width = 150, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("map.diff.newBytes"), Width = 150, TextAlign = HorizontalAlignment.Right },
        ]);
        var page = new TabPage(MapI18n.T("map.diff.types"));
        page.Controls.Add(_typeList);
        _tabs.TabPages.Add(page);
    }

    private void BuildContainerTab()
    {
        _containerList.Columns.AddRange([
            new ColumnHeader { Text = MapI18n.T("common.status"), Width = 80 },
            new ColumnHeader { Text = MapI18n.T("common.container"), Width = 560 },
            new ColumnHeader { Text = MapI18n.T("map.diff.oldCount"), Width = 120, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("map.diff.newCount"), Width = 120, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("map.diff.oldBytes"), Width = 150, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = MapI18n.T("map.diff.newBytes"), Width = 150, TextAlign = HorizontalAlignment.Right },
        ]);
        var page = new TabPage(MapI18n.T("map.diff.containers"));
        page.Controls.Add(_containerList);
        _tabs.TabPages.Add(page);
    }

    private async Task CompareAsync()
    {
        if (_operation is not null) return;
        var oldPath = _oldPath.Text.Trim();
        var newPath = _newPath.Text.Trim();
        if (!File.Exists(oldPath))
        {
            MessageBox.Show(this, MapI18n.T("map.diff.selectOld"), MapI18n.T("map.dialog.diff"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!File.Exists(newPath))
        {
            MessageBox.Show(this, MapI18n.T("map.diff.selectNew"), MapI18n.T("map.dialog.diff"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _operation = new CancellationTokenSource();
        var token = _operation.Token;
        SetBusy(true);
        try
        {
            var progress = new Progress<string>(stage =>
            {
                if (!_closing && !IsDisposed) _status.Text = stage;
            });
            var diff = await Task.Run(() => new MapDiffReader(oldPath, newPath, progress, token), token)
                .ConfigureAwait(true);
            if (_closing || IsDisposed)
            {
                diff.Dispose();
                return;
            }
            ClearResult();
            _diff = diff;
            OldPath = diff.OldPath;
            NewPath = diff.NewPath;
            _oldPath.Text = diff.OldPath;
            _newPath.Text = diff.NewPath;
            PopulateSummary(diff);
            BindRows(diff);
            _status.Text = MapI18n.T("map.diff.status",
                diff.Counts.AddedObjects, diff.Counts.RemovedObjects, diff.Counts.ChangedObjects,
                diff.Counts.AddedSources, diff.Counts.RemovedSources, diff.Counts.ChangedSources);
        }
        catch (OperationCanceledException)
        {
            if (!_closing && !IsDisposed) _status.Text = MapI18n.T("map.diff.canceled");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or SqliteException)
        {
            if (!_closing && !IsDisposed)
            {
                MessageBox.Show(this, ex.Message, MapI18n.T("map.dialog.diff"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                _status.Text = MapI18n.T("map.diff.failed");
            }
        }
        finally
        {
            _operation.Dispose();
            _operation = null;
            if (!_closing && !IsDisposed) SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _compare.Enabled = !busy;
        _oldBrowse.Enabled = !busy;
        _newBrowse.Enabled = !busy;
        _oldPath.Enabled = !busy;
        _newPath.Enabled = !busy;
        _progress.Visible = busy;
        _progress.MarqueeAnimationSpeed = busy ? 30 : 0;
        _tabs.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        UpdateActionState();
    }

    private void UpdateActionState()
    {
        var ready = _operation is null;
        _objectFilter.Enabled = ready && _diff is not null;
        _objectSearch.Enabled = ready && _diff is not null;
    }

    private void ClearResult()
    {
        _objectQuery?.Dispose();
        _objectQuery = null;
        _objectRows.Clear();
        _sourceRows.Clear();
        _typeRows.Clear();
        _containerRows.Clear();
        _summaryList.Items.Clear();
        _objectDetail.Items.Clear();
        _objectCount.Text = MapI18n.T("map.diff.objectsCount", 0);
        _diff?.Dispose();
        _diff = null;
    }

    private void BindRows(MapDiffReader diff)
    {
        _sourceRows.SetRows(diff.Sources);
        _typeRows.SetRows(diff.Types);
        _containerRows.SetRows(diff.Containers);
        ReloadObjectQuery();
    }

    private void ReloadObjectQuery()
    {
        if (_diff is null || _closing || IsDisposed) return;
        var filter = (_objectFilter.SelectedItem as ObjectFilterItem)?.Status;
        var search = string.IsNullOrWhiteSpace(_objectSearch.Text) ? null : _objectSearch.Text;
        MapDiffObjectQuery query;
        try
        {
            query = _diff.CreateObjectQuery(filter, search);
        }
        catch (SqliteException ex)
        {
            _status.Text = MapI18n.T("map.diff.queryFailed", ex.Message);
            return;
        }
        var previous = _objectQuery;
        _objectQuery = query;
        _objectRows.SetRows(query);
        _objectCount.Text = MapI18n.T("map.diff.objectsCount", query.Count);
        _objectDetail.Items.Clear();
        previous?.Dispose();
    }

    private void PopulateSummary(MapDiffReader diff)
    {
        _summaryList.BeginUpdate();
        try
        {
            _summaryList.Items.Clear();
            AddSummary(MapI18n.T("map.info.mapFile"), diff.OldPath, diff.NewPath);
            AddSummary(MapI18n.T("map.info.gamePlugin"), PluginText(diff.OldInfo), PluginText(diff.NewInfo));
            AddSummary(MapI18n.T("map.info.created"), diff.OldInfo.CreatedUtc, diff.NewInfo.CreatedUtc);
            AddSummary(MapI18n.T("map.info.complete"), CompleteText(diff.OldInfo), CompleteText(diff.NewInfo));
            AddSummary(MapI18n.T("map.info.rootPath"), diff.OldInfo.RootPath, diff.NewInfo.RootPath);
            AddSummary(MapI18n.T("map.info.sources"), diff.OldInfo.SourceCount.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.SourceCount.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.units"), diff.OldInfo.UnitCount.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.UnitCount.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.files"), diff.OldInfo.FileCount.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.FileCount.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.objects"), diff.OldInfo.ObjectCount.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.ObjectCount.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.references"), diff.OldInfo.ReferenceCount.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.ReferenceCount.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.errors"), diff.OldInfo.ErrorCount.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.ErrorCount.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.warnings"), diff.OldInfo.WarningCount.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.WarningCount.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.sourceBytes"), diff.OldInfo.TotalSourceBytes.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.TotalSourceBytes.ToString("N0", CultureInfo.InvariantCulture));
            AddSummary(MapI18n.T("map.info.objectBytes"), diff.OldInfo.TotalObjectBytes.ToString("N0", CultureInfo.InvariantCulture),
                diff.NewInfo.TotalObjectBytes.ToString("N0", CultureInfo.InvariantCulture));
            AddDiffSummary(MapI18n.T("map.diff.objectsAdded"), diff.Counts.AddedObjects, MapDiffStatus.Added);
            AddDiffSummary(MapI18n.T("map.diff.objectsRemoved"), diff.Counts.RemovedObjects, MapDiffStatus.Removed);
            AddDiffSummary(MapI18n.T("map.diff.objectsChanged"), diff.Counts.ChangedObjects, MapDiffStatus.Changed);
            AddDiffSummary(MapI18n.T("map.diff.sourcesAdded"), diff.Counts.AddedSources, MapDiffStatus.Added);
            AddDiffSummary(MapI18n.T("map.diff.sourcesRemoved"), diff.Counts.RemovedSources, MapDiffStatus.Removed);
            AddDiffSummary(MapI18n.T("map.diff.sourcesChanged"), diff.Counts.ChangedSources, MapDiffStatus.Changed);
        }
        finally
        {
            _summaryList.EndUpdate();
        }
    }

    private void AddSummary(string field, string oldValue, string newValue)
        => _summaryList.Items.Add(new ListViewItem([field, oldValue, newValue]));

    private void AddDiffSummary(string field, int count, MapDiffStatus status)
    {
        var item = new ListViewItem([field, string.Empty, count.ToString("N0", CultureInfo.InvariantCulture)])
        {
            BackColor = RowColor(status),
            UseItemStyleForSubItems = true,
        };
        _summaryList.Items.Add(item);
    }

    private void ShowObjectDetails()
    {
        _objectDetail.BeginUpdate();
        try
        {
            _objectDetail.Items.Clear();
            if (_objectQuery is null || _objectList.SelectedIndices.Count != 1) return;
            var index = _objectList.SelectedIndices[0];
            if ((uint)index >= (uint)_objectQuery.Count) return;
            var row = _objectQuery.GetRow(index);
            AddDetail(MapI18n.T("common.status"), string.Empty, row.StatusText);
            AddDetail(MapI18n.T("common.name"), row.OldName ?? string.Empty, row.NewName ?? string.Empty);
            AddDetail(MapI18n.T("common.type"),
                row.OldTypeName is null ? string.Empty : $"{row.OldTypeName} [{row.OldClassId}]",
                row.NewTypeName is null ? string.Empty : $"{row.NewTypeName} [{row.NewClassId}]");
            AddDetail(MapI18n.T("common.container"), row.OldContainerPath ?? string.Empty, row.NewContainerPath ?? string.Empty);
            AddDetail(MapI18n.T("map.diff.dataSize"), NullableNumber(row.OldSize), NullableNumber(row.NewSize));
            AddDetail(MapI18n.T("map.detail.sha256"), row.OldHashHex, row.NewHashHex);
            AddDetail(MapI18n.T("common.source"), row.SourcePath, row.SourcePath);
            AddDetail(MapI18n.T("map.detail.node"), row.NodePath, row.NodePath);
            AddDetail(MapI18n.T("common.pathId"), row.PathId.ToString(CultureInfo.InvariantCulture),
                row.PathId.ToString(CultureInfo.InvariantCulture));
        }
        finally
        {
            _objectDetail.EndUpdate();
        }
    }

    private void AddDetail(string field, string oldValue, string newValue)
        => _objectDetail.Items.Add(new ListViewItem([field, oldValue, newValue]));

    private static string NullableNumber(long? value)
        => value is { } number ? number.ToString("N0", CultureInfo.InvariantCulture) : string.Empty;

    private static string PluginText(MapInfo info) => $"{info.PluginName} [{info.PluginId}]";

    private static string CompleteText(MapInfo info)
        => info.Complete ? MapI18n.T("common.yes") : MapI18n.T("common.noIncomplete");

    private static string SourceState(int? status) => status switch
    {
        MapSourceStatus.Indexed => MapI18n.T("map.source.indexed"),
        MapSourceStatus.Empty => MapI18n.T("map.source.empty"),
        MapSourceStatus.Failed => MapI18n.T("map.source.failed"),
        _ => string.Empty,
    };

    private static ListViewItem CreateObjectItem(MapDiffObjectRow row)
        => DiffItem(row.Status, [
            row.StatusText,
            row.Name,
            row.TypeName,
            row.ContainerPath,
            row.SourcePath,
            row.PathId.ToString(CultureInfo.InvariantCulture),
            NullableNumber(row.OldSize),
            NullableNumber(row.NewSize),
        ]);

    private static ListViewItem CreateSourceItem(MapDiffSourceRow row)
        => DiffItem(row.Status, [
            row.StatusText,
            row.RelativePath,
            row.OldSize?.ToString("N0", CultureInfo.InvariantCulture) ?? string.Empty,
            row.NewSize?.ToString("N0", CultureInfo.InvariantCulture) ?? string.Empty,
            SourceState(row.OldStatus),
            SourceState(row.NewStatus),
            row.OldHashHex,
            row.NewHashHex,
        ]);

    private static ListViewItem CreateTypeItem(MapDiffTypeRow row)
        => DiffItem(row.Status, [
            row.StatusText,
            row.TypeName,
            row.ClassId.ToString(CultureInfo.InvariantCulture),
            row.OldCount.ToString("N0", CultureInfo.InvariantCulture),
            row.NewCount.ToString("N0", CultureInfo.InvariantCulture),
            row.OldSize.ToString("N0", CultureInfo.InvariantCulture),
            row.NewSize.ToString("N0", CultureInfo.InvariantCulture),
        ]);

    private static ListViewItem CreateContainerItem(MapDiffContainerRow row)
        => DiffItem(row.Status, [
            row.StatusText,
            row.Path,
            row.OldCount.ToString("N0", CultureInfo.InvariantCulture),
            row.NewCount.ToString("N0", CultureInfo.InvariantCulture),
            row.OldSize.ToString("N0", CultureInfo.InvariantCulture),
            row.NewSize.ToString("N0", CultureInfo.InvariantCulture),
        ]);

    private static ListViewItem DiffItem(MapDiffStatus status, string[] values)
    {
        var item = new ListViewItem(values[0])
        {
            BackColor = RowColor(status),
            UseItemStyleForSubItems = true,
        };
        for (var i = 1; i < values.Length; i++) item.SubItems.Add(values[i]);
        return item;
    }

    private static Color RowColor(MapDiffStatus status) => status switch
    {
        MapDiffStatus.Added => Color.FromArgb(198, 239, 206),
        MapDiffStatus.Removed => Color.FromArgb(255, 199, 206),
        MapDiffStatus.Changed => Color.FromArgb(255, 235, 156),
        _ => SystemColors.Window,
    };

    private void BrowseInto(TextBox target)
    {
        using var dialog = new OpenFileDialog
        {
            Title = MapI18n.T("map.dialog.openMap"),
            Filter = MapI18n.T("map.filter.map"),
            CheckFileExists = true,
        };
        if (!string.IsNullOrWhiteSpace(target.Text))
        {
            var directory = Path.GetDirectoryName(target.Text);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                dialog.InitialDirectory = directory;
        }
        if (dialog.ShowDialog(this) == DialogResult.OK) target.Text = dialog.FileName;
    }

    private static ListView DetailsView() => new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        GridLines = false,
        UseCompatibleStateImageBehavior = false,
    };

    private static ListView VirtualView() => new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = false,
        HideSelection = false,
        VirtualMode = true,
        GridLines = false,
        UseCompatibleStateImageBehavior = false,
    };

    private sealed record ObjectFilterItem(MapDiffStatus? Status, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed class VirtualList<TRow>
    {
        private readonly ListView _list;
        private readonly Func<TRow, ListViewItem> _factory;
        private IReadOnlyList<TRow> _rows = [];

        public VirtualList(ListView list, Func<TRow, ListViewItem> factory)
        {
            _list = list;
            _factory = factory;
            list.RetrieveVirtualItem += OnRetrieve;
        }

        public void SetRows(IReadOnlyList<TRow> rows)
        {
            _rows = rows;
            _list.VirtualListSize = rows.Count;
            _list.Invalidate();
        }

        public void Clear()
        {
            _rows = [];
            _list.VirtualListSize = 0;
            _list.Invalidate();
        }

        private void OnRetrieve(object? sender, RetrieveVirtualItemEventArgs e)
        {
            try
            {
                e.Item = (uint)e.ItemIndex < (uint)_rows.Count
                    ? _factory(_rows[e.ItemIndex])
                    : new ListViewItem(string.Empty);
            }
            catch (ObjectDisposedException)
            {
                // The form can outlive the paged query by one native WM_DESTROY callback.
                e.Item = new ListViewItem(string.Empty);
            }
        }
    }
}
