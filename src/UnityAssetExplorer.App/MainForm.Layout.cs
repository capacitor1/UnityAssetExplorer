using UnityAssetExplorer.App.Dialogs;
using UnityAssetExplorer.App.Ui;

namespace UnityAssetExplorer.App;

public sealed partial class MainForm
{
    private void BuildUi()
    {
        SuspendLayout();

        _menu = new MenuStrip { BackColor = SystemColors.MenuBar };
        _filterTypeMenu = new ToolStripMenuItem("Filter Type");
        _allTypesItem = new ToolStripMenuItem("All") { CheckOnClick = true, Checked = true };
        _allTypesItem.Click += OnAllTypesClick;
        _filterTypeMenu.DropDownItems.Add(_allTypesItem);

        _menu.Items.AddRange([BuildFileMenu(), BuildOptionsMenu(), BuildExportMenu(), BuildAdvancedExportMenu(),
            BuildMapMenu(), _filterTypeMenu, BuildAboutMenu()]);
        MainMenuStrip = _menu;

        _split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            TabStop = false,
        };

        _leftTabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(17, 3),
            SizeMode = TabSizeMode.Fixed,
        };
        _hierarchyPage = BuildHierarchyPage();
        _assetListPage = BuildAssetListPage();
        _classesPage = BuildClassesPage();
        _leftTabs.Controls.AddRange([_hierarchyPage, _assetListPage, _classesPage]);
        _leftTabs.SelectedIndexChanged += OnLeftTabChanged;

        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Bottom,
            Height = 16,
            Step = 1,
            Style = ProgressBarStyle.Continuous,
            Minimum = 0,
            Maximum = 1,
        };
        _progressPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 20,
            Padding = new Padding(1, 3, 1, 1),
        };
        _progressPanel.Controls.Add(_progressBar);

        _rightTabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(17, 3),
            SizeMode = TabSizeMode.Fixed,
        };
        _previewPage = BuildPreviewPage();
        _dumpPage = new TabPage("Dump");
        _dumpViewer = new TextViewer { Dock = DockStyle.Fill };
        _dumpPage.Controls.Add(_dumpViewer);
        _dumpMessage = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            BackColor = SystemColors.ControlDark, ForeColor = SystemColors.ControlLightLight,
            Text = "Select an asset to view its serialized fields." };
        _dumpPage.Controls.Add(_dumpMessage);
        _rightTabs.Controls.AddRange([_previewPage, _dumpPage]);
        _rightTabs.SelectedIndexChanged += (_, _) =>
        {
            if (_lastSelectedEntry is { } entry) ShowPreview(entry);
        };
        _imageViewer.ReadFailed += OnPreviewReadFailed;
        _textViewer.ReadFailed += OnPreviewReadFailed;
        _dumpViewer.ReadFailed += OnPreviewReadFailed;

        _statusLabel = new ToolStripStatusLabel
        {
            Spring = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Ready to go",
        };
        _statusStrip = new StatusStrip { BackColor = SystemColors.MenuBar };
        _statusStrip.Items.Add(_statusLabel);

        _split.Panel1.Controls.Add(_leftTabs);
        _split.Panel1.Controls.Add(_progressPanel);
        _split.Panel2.Controls.Add(_rightTabs);
        _split.Panel2.Controls.Add(_statusStrip);

        Controls.Add(_split);
        Controls.Add(_menu);

        ResumeLayout(true);
    }

    private ToolStripMenuItem BuildFileMenu()
    {
        var menu = new ToolStripMenuItem("File");

        var loadFile = new ToolStripMenuItem("Load file") { ShortcutKeys = Keys.Control | Keys.O };
        loadFile.Click += OnLoadFile;
        var loadFolder = new ToolStripMenuItem("Load folder")
        {
            ShortcutKeys = Keys.Control | Keys.Shift | Keys.O,
        };
        loadFolder.Click += OnLoadFolder;
        var reset = new ToolStripMenuItem("Reset") { ShortcutKeys = Keys.Control | Keys.R };
        reset.Click += OnReset;
        _abortMenuItem = new ToolStripMenuItem("Abort") { Enabled = false };
        _abortMenuItem.Click += OnAbort;
        var exit = new ToolStripMenuItem("Exit");
        exit.Click += OnExit;

        menu.DropDownItems.AddRange([loadFile, loadFolder, new ToolStripSeparator(), reset,
            _abortMenuItem, new ToolStripSeparator(), exit]);
        return menu;
    }

    private ToolStripMenuItem BuildOptionsMenu()
    {
        var menu = new ToolStripMenuItem("Options");

        var game = new ToolStripMenuItem("Select Game...");
        game.Click += OnSelectGame;
        var unityCnKey = new ToolStripMenuItem("Select UnityCN Key");
        unityCnKey.Click += OnSelectUnityCnKey;
        var unityVersion = new ToolStripMenuItem("Custom Unity Version...");
        unityVersion.Click += OnCustomUnityVersion;
        var exportOptions = new ToolStripMenuItem("Export options...");
        exportOptions.Click += OnExportOptions;

        _previewEnabledItem = new ToolStripMenuItem("Preview enabled") { CheckOnClick = true };
        _previewEnabledItem.Checked = _previewEnabled;
        _previewEnabledItem.CheckedChanged += OnPreviewEnabledChanged;

        _displayInfoItem = new ToolStripMenuItem("Display asset information") { CheckOnClick = true };
        _displayInfoItem.Checked = _displayAssetInfo;
        _displayInfoItem.CheckedChanged += OnDisplayInfoChanged;

        _showAllTypesItem = new ToolStripMenuItem("Show unsupported asset types") { CheckOnClick = true };
        _showAllTypesItem.Checked = _showAllTypes;
        _showAllTypesItem.CheckedChanged += OnShowAllTypesChanged;

        var debug = new ToolStripMenuItem("Debug");
        var diagnostics = new ToolStripMenuItem("Diagnostics...");
        diagnostics.Click += (_, _) =>
        {
            var diagnosticsSnapshot = (_session?.Diagnostics.Snapshot() ?? []).Concat(_hostDiagnostics.Snapshot()).ToArray();
            using var dialog = new DiagnosticsDialog(diagnosticsSnapshot, _session?.Trace);
            dialog.ShowDialog(this);
        };
        debug.DropDownItems.Add(diagnostics);

        var reclaim = new ToolStripMenuItem("Reclaim memory");
        reclaim.Click += OnReclaimMemory;

        menu.DropDownItems.AddRange([game, unityCnKey, unityVersion, new ToolStripSeparator(), exportOptions,
            new ToolStripSeparator(), _previewEnabledItem, _displayInfoItem, _showAllTypesItem,
            new ToolStripSeparator(), reclaim, debug]);
        return menu;
    }

    private ToolStripMenuItem BuildExportMenu()
    {
        var menu = new ToolStripMenuItem("Export");

        var all = new ToolStripMenuItem("All assets");
        all.Click += OnExportAll;
        var selected = new ToolStripMenuItem("Selected assets");
        selected.Click += OnExportSelected;
        var filtered = new ToolStripMenuItem("Filtered assets");
        filtered.Click += OnExportFiltered;

        var raw = new ToolStripMenuItem("Raw");
        var rawAll = new ToolStripMenuItem("All assets");
        rawAll.Click += OnExportAllRaw;
        var rawSelected = new ToolStripMenuItem("Selected assets");
        rawSelected.Click += OnExportSelectedRaw;
        var rawFiltered = new ToolStripMenuItem("Filtered assets");
        rawFiltered.Click += OnExportFilteredRaw;
        raw.DropDownItems.AddRange([rawAll, rawSelected, rawFiltered]);

        var dump = new ToolStripMenuItem("Dump");
        var dumpAll = new ToolStripMenuItem("All assets");
        dumpAll.Click += OnExportAllDump;
        var dumpSelected = new ToolStripMenuItem("Selected assets");
        dumpSelected.Click += OnExportSelectedDump;
        var dumpFiltered = new ToolStripMenuItem("Filtered assets");
        dumpFiltered.Click += OnExportFilteredDump;
        dump.DropDownItems.AddRange([dumpAll, dumpSelected, dumpFiltered]);

        var exportOptions = new ToolStripMenuItem("Export options...");
        exportOptions.Click += OnExportOptions;

        menu.DropDownItems.AddRange([all, selected, filtered, new ToolStripSeparator(), raw, dump,
            new ToolStripSeparator(), exportOptions]);
        return menu;
    }

    private ToolStripMenuItem BuildAdvancedExportMenu()
    {
        var menu = new ToolStripMenuItem("Advanced Export");

        var live2D = new ToolStripMenuItem("Cubism L2D");
        var preferOriginal = new ToolStripMenuItem("Prefer existing TextAssets")
        {
            CheckOnClick = true,
            Checked = _settings.PreferOriginalLive2DTextAssets,
        };
        preferOriginal.CheckedChanged += (_, _) =>
        {
            _settings.PreferOriginalLive2DTextAssets = preferOriginal.Checked;
            SaveSettings();
        };
        var live2DAll = new ToolStripMenuItem("Export All");
        live2DAll.Click += OnExportLive2DAll;
        var live2DSelected = new ToolStripMenuItem("Export From Selected MonoBehaviour");
        live2DSelected.Click += OnExportLive2DSelected;
        live2D.DropDownItems.AddRange([preferOriginal, new ToolStripSeparator(), live2DAll, live2DSelected]);

        var spine = new ToolStripMenuItem("Spine");
        var spineAll = new ToolStripMenuItem("Export All");
        spineAll.Click += OnExportSpineAll;
        var spineSelected = new ToolStripMenuItem("Export From Selected MonoBehaviour");
        spineSelected.Click += OnExportSpineSelected;
        spine.DropDownItems.AddRange([spineAll, spineSelected]);

        menu.DropDownItems.AddRange([live2D, spine]);
        return menu;
    }

    private ToolStripMenuItem BuildMapMenu()
    {
        var menu = new ToolStripMenuItem("Map");
        var open = new ToolStripMenuItem("Open Map...");
        open.Click += (_, _) => LaunchMap(["--open"]);
        var build = new ToolStripMenuItem("Build Map...");
        build.Click += (_, _) => LaunchMap(["--build"]);
        menu.DropDownItems.AddRange([open, build]);
        return menu;
    }

    private ToolStripMenuItem BuildAboutMenu()
    {
        var menu = new ToolStripMenuItem("About");
        menu.Click += (_, _) =>
        {
            using var dialog = new AboutDialog();
            dialog.ShowDialog(this);
        };
        return menu;
    }

    private TabPage BuildHierarchyPage()
    {
        var page = new TabPage("Scene Hierarchy");
        _treeSearch = new TextBox
        {
            Dock = DockStyle.Top,
            PlaceholderText = "Search hierarchy (Enter)",
        };
        _treeSearch.KeyDown += OnTreeSearchKeyDown;
        _sceneTreeView = new VirtualTreeView { Dock = DockStyle.Fill };
        _sceneTreeView.SelectionChanged += (_, _) =>
        {
            if (_sceneTreeView.SelectedNode is { Entry: { } entry } && !_closing)
            { _lastSelectedEntry = entry; ShowPreview(entry); }
        };
        _hierarchyOverlay = new ProgressOverlay();
        _hierarchyOverlay.CancelRequested += OnCancelHierarchyBuild;
        page.Controls.Add(_sceneTreeView);
        page.Controls.Add(_treeSearch);
        page.Controls.Add(_hierarchyOverlay);
        page.Resize += (_, _) => _hierarchyOverlay.PositionWithin(page);
        _hierarchyOverlay.BringToFront();
        return page;
    }

    private TabPage BuildAssetListPage()
    {
        var page = new TabPage("Asset List");
        _listSearch = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = "Search literal (case-sensitive): name, type, container or path id",
            Margin = new Padding(0, 1, 2, 1),
        };
        _listSearch.TextChanged += OnListSearchTextChanged;
        _listSearch.KeyDown += OnListSearchKeyDown;

        _searchModeButton = new Button
        {
            Dock = DockStyle.Fill,
            Text = "C",
            FlatStyle = FlatStyle.Flat,
            TabStop = false,
            Margin = new Padding(0),
            AccessibleName = "Search mode",
        };
        _searchModeButton.Click += OnSearchModeClick;
        _searchToolTip = new ToolTip();
        _searchToolTip.SetToolTip(_searchModeButton,
            "Search mode (click to cycle):\r\n" +
            "C = literal substring (case-sensitive)\r\n" +
            "* = wildcard (* and ?) whole field\r\n" +
            "R = regular expression\r\n\r\n" +
            "Syntax works in every mode: size:>=56 type:Animator path:\"assets/models/\"\r\n" +
            "space = AND, | = OR, parentheses change precedence; quote spaces and regex groups.");

        var searchRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 26,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30f));
        searchRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        searchRow.Controls.Add(_listSearch, 0, 0);
        searchRow.Controls.Add(_searchModeButton, 1, 0);

        _assetListView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            VirtualMode = true,
            FullRowSelect = true,
            GridLines = true,
            HideSelection = false,
            MultiSelect = true,
            UseCompatibleStateImageBehavior = false,
            BackColor = SystemColors.Window,
        };
        _assetListView.Columns.AddRange([
            new ColumnHeader { Text = "Name", Width = 170 },
            new ColumnHeader { Text = "Container", Width = 120 },
            new ColumnHeader { Text = "Type", Width = 100 },
            new ColumnHeader { Text = "PathID", Width = 90 },
            new ColumnHeader { Text = "Size", Width = 70 },
        ]);
        _assetListView.RetrieveVirtualItem += OnRetrieveVirtualItem;
        _assetListView.ItemSelectionChanged += OnAssetSelectionChanged;
        _assetListView.ColumnClick += OnAssetListColumnClick;

        var listMenu = new ContextMenuStrip();
        var copyName = new ToolStripMenuItem("Copy name");
        copyName.Click += OnCopySelectedName;
        var copyPathId = new ToolStripMenuItem("Copy path id");
        copyPathId.Click += OnCopySelectedPathId;
        var exportSelected = new ToolStripMenuItem("Export selected assets");
        exportSelected.Click += OnExportSelected;
        var exportSelectedRaw = new ToolStripMenuItem("Export selected as Raw");
        exportSelectedRaw.Click += OnExportSelectedRaw;
        var exportSelectedDump = new ToolStripMenuItem("Export selected as Dump");
        exportSelectedDump.Click += OnExportSelectedDump;
        listMenu.Items.AddRange([copyName, copyPathId, new ToolStripSeparator(),
            exportSelected, exportSelectedRaw, exportSelectedDump]);
        _assetListView.ContextMenuStrip = listMenu;

        _listFilterOverlay = new ProgressOverlay();
        _listFilterOverlay.CancelRequested += OnCancelListFilter;

        page.Controls.Add(_assetListView);
        page.Controls.Add(searchRow);
        page.Controls.Add(_listFilterOverlay);
        page.Resize += (_, _) => _listFilterOverlay.PositionWithin(page);
        _listFilterOverlay.BringToFront();
        return page;
    }

    private TabPage BuildClassesPage()
    {
        var page = new TabPage("Asset Classes");
        _classesListView = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            UseCompatibleStateImageBehavior = false,
        };
        _classesListView.Columns.AddRange([
            new ColumnHeader { Text = "ID", Width = 80 },
            new ColumnHeader { Text = "Name", Width = 280 },
            new ColumnHeader { Text = "TypeTree", Width = 80 },
        ]);
        _classesListView.ItemSelectionChanged += OnClassSelectionChanged;
        page.Controls.Add(_classesListView);
        return page;
    }

    private TabPage BuildPreviewPage()
    {
        var page = new TabPage("Preview");
        var host = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = SystemColors.ControlDark,
        };

        _previewMessage = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = SystemColors.ControlLightLight,
            BackColor = SystemColors.ControlDark,
            Text = "Open a file or folder to begin.",
        };
        _imageViewer = new ImageViewer { Dock = DockStyle.Fill, Visible = false };
        _textViewer = new TextViewer { Dock = DockStyle.Fill, Visible = false };
        _fontView = new FontSampleView { Dock = DockStyle.Fill, Visible = false };
        _modelViewer = new ModelViewer { Dock = DockStyle.Fill, Visible = false };
        _audioViewer = new AudioViewer { Dock = DockStyle.Fill, Visible = false };
        _videoViewer = new VideoViewer { Dock = DockStyle.Fill, Visible = false };

        host.Controls.Add(_imageViewer);
        host.Controls.Add(_textViewer);
        host.Controls.Add(_fontView);
        host.Controls.Add(_modelViewer);
        host.Controls.Add(_audioViewer);
        host.Controls.Add(_videoViewer);
        host.Controls.Add(_previewMessage);

        // Adding to a visible parent can publish child handles; enforce the initial hidden state
        // after parenting so only the message label paints at startup.
        _imageViewer.Visible = false;
        _textViewer.Visible = false;
        _fontView.Visible = false;
        _modelViewer.Visible = false;
        _audioViewer.Visible = false;
        _videoViewer.Visible = false;
        _previewMessage.BringToFront();

        _previewProgressPanel = new Panel { Dock = DockStyle.Bottom, Height = 34, Visible = false, Padding = new(4) };
        _previewProgressLabel = new Label { Dock = DockStyle.Left, Width = 190, TextAlign = ContentAlignment.MiddleLeft, Text = "Preparing preview..." };
        _previewProgressBar = new ProgressBar { Dock = DockStyle.Fill, Minimum = 0, Maximum = 1000, Style = ProgressBarStyle.Continuous };
        _previewCancelButton = new Button { Dock = DockStyle.Right, Width = 82, Text = "Cancel" };
        _previewCancelButton.Click += (_, _) =>
        {
            CancelPreview();
            ShowPreviewMessage("Preview canceled.");
        };
        _previewProgressPanel.Controls.Add(_previewProgressBar);
        _previewProgressPanel.Controls.Add(_previewCancelButton);
        _previewProgressPanel.Controls.Add(_previewProgressLabel);

        page.Controls.Add(host);
        page.Controls.Add(_previewProgressPanel);
        return page;
    }

    private void OnAllTypesClick(object? sender, EventArgs e)
    {
        _updatingTypeMenu = true;
        try
        {
            foreach (var item in _typeMenuItems.Values)
            {
                item.Checked = false;
            }

            _selectedTypes.Clear();
            _allTypesItem.Checked = true;
        }
        finally
        {
            _updatingTypeMenu = false;
        }

        StartFilter();
    }

    private void OnTypeItemChanged(object? sender, EventArgs e)
    {
        if (_updatingTypeMenu || sender is not ToolStripMenuItem { Tag: int classId } item)
        {
            return;
        }

        if (item.Checked)
        {
            _selectedTypes.Add(classId);
        }
        else
        {
            _selectedTypes.Remove(classId);
        }

        _updatingTypeMenu = true;
        try
        {
            _allTypesItem.Checked = _selectedTypes.Count == 0;
        }
        finally
        {
            _updatingTypeMenu = false;
        }

        StartFilter();
    }

    private void OnShowAllTypesChanged(object? sender, EventArgs e)
    {
        _showAllTypes = _showAllTypesItem.Checked;
        RebuildTypeFilterMenu();
        StartFilter();
    }

    private void OnPreviewEnabledChanged(object? sender, EventArgs e)
    {
        _previewEnabled = _previewEnabledItem.Checked;
        _settings.PreviewEnabled = _previewEnabled;
        SaveSettings();
        if (!_previewEnabled)
        {
            CancelPreview();
            ShowPreviewMessage("Preview disabled.");
            return;
        }

        if (_lastSelectedEntry is not null)
        {
            ShowPreview(_lastSelectedEntry);
        }
    }

    private void OnDisplayInfoChanged(object? sender, EventArgs e)
    {
        _displayAssetInfo = _displayInfoItem.Checked;
        _settings.DisplayAssetInfo = _displayAssetInfo;
        SaveSettings();
        SetPreviewInfo(_previewInfoText);
    }
}
