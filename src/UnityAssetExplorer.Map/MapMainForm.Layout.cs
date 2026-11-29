namespace UnityAssetExplorer.Map;

public sealed partial class MapMainForm
{
    private MenuStrip _menu = null!;
    private ToolStrip _toolbar = null!;
    private ToolStripButton _openButton = null!;
    private ToolStripButton _buildButton = null!;
    private ToolStripButton _locateButton = null!;
    private ToolStripButton _exportButton = null!;
    private ToolStripButton _exportDependenciesButton = null!;
    private ToolStripTextBox _searchBox = null!;
    private ToolStripComboBox _typeBox = null!;
    private SplitContainer _mainSplit = null!;
    private TabControl _leftTabs = null!;
    private TreeView _sourceTree = null!;
    private TreeView _containerTree = null!;
    private SplitContainer _rightSplit = null!;
    private ListView _objectList = null!;
    private TabControl _detailsTabs = null!;
    private ListView _detailList = null!;
    private ListView _dependencyList = null!;
    private ListView _referencedByList = null!;
    private ListView _mapInfoList = null!;
    private StatusStrip _statusStrip = null!;
    private ToolStripStatusLabel _statusLabel = null!;
    private ToolStripStatusLabel _selectionLabel = null!;
    private TableLayoutPanel _progressPanel = null!;
    private ProgressBar _progressBar = null!;
    private Label _progressLabel = null!;
    private Button _cancelButton = null!;
    private System.Windows.Forms.Timer _searchTimer = null!;

    private void BuildUi()
    {
        SuspendLayout();
        _menu = new MenuStrip { BackColor = SystemColors.MenuBar };
        _menu.Items.AddRange([BuildFileMenu(), BuildViewMenu(), BuildOptionsMenu(), BuildHelpMenu()]);
        MainMenuStrip = _menu;

        _toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, BackColor = SystemColors.MenuBar };
        _openButton = ToolButton("Open Map...", (_, _) => OnOpenMap());
        _buildButton = ToolButton("Build Map...", (_, _) => OnBuildMap());
        _locateButton = ToolButton("Locate Sources...", (_, _) => OnLocateSources());
        _exportButton = ToolButton("Export Selected", (_, _) => OnExportSelected());
        _exportDependenciesButton = ToolButton("Export With Dependencies", (_, _) => OnExportSelectedWithDependencies());
        _searchBox = new ToolStripTextBox { Width = 520, ToolTipText = "Search name, container or type" };
        _searchBox.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        _typeBox = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
        _typeBox.SelectedIndexChanged += (_, _) => ReloadQuery();
        _toolbar.Items.AddRange([
            _openButton, _buildButton, _locateButton,
            new ToolStripSeparator(),
            _exportButton, _exportDependenciesButton,
            new ToolStripSeparator(),
            new ToolStripLabel("Search"), _searchBox,
            new ToolStripLabel("Type"), _typeBox,
        ]);

        _mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            TabStop = false,
        };
        _leftTabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(17, 3), SizeMode = TabSizeMode.Fixed };
        var sourcesPage = new TabPage("Sources");
        _sourceTree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true };
        _sourceTree.AfterSelect += (_, _) => OnSourceSelected();
        sourcesPage.Controls.Add(_sourceTree);
        var containersPage = new TabPage("Containers");
        _containerTree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true };
        _containerTree.AfterSelect += (_, _) => OnContainerSelected();
        containersPage.Controls.Add(_containerTree);
        _leftTabs.Controls.AddRange([sourcesPage, containersPage]);

        _rightSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BorderStyle = BorderStyle.FixedSingle,
            TabStop = false,
        };
        _objectList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = true,
            HideSelection = false,
            VirtualMode = true,
            GridLines = false,
            UseCompatibleStateImageBehavior = false,
        };
        _objectList.Columns.AddRange([
            new ColumnHeader { Text = "Name", Width = 280 },
            new ColumnHeader { Text = "Type", Width = 120 },
            new ColumnHeader { Text = "Container", Width = 340 },
            new ColumnHeader { Text = "Source", Width = 220 },
            new ColumnHeader { Text = "PathID", Width = 120 },
            new ColumnHeader { Text = "Size", Width = 90, TextAlign = HorizontalAlignment.Right },
            new ColumnHeader { Text = "Hash", Width = 160 },
        ]);
        _objectList.RetrieveVirtualItem += OnRetrieveVirtualItem;
        _objectList.SelectedIndexChanged += (_, _) => OnObjectSelectionChanged();
        _objectList.ColumnClick += OnObjectColumnClick;

        _detailsTabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(17, 3), SizeMode = TabSizeMode.Fixed };
        _detailList = DetailsView();
        _dependencyList = DetailsView();
        _referencedByList = DetailsView();
        _mapInfoList = DetailsView();
        _detailList.Columns.AddRange([
            new ColumnHeader { Text = "Field", Width = 160 },
            new ColumnHeader { Text = "Value", Width = 880 },
        ]);
        foreach (var list in new[] { _dependencyList, _referencedByList })
        {
            list.Columns.AddRange([
                new ColumnHeader { Text = "Relation", Width = 160 },
                new ColumnHeader { Text = "Name", Width = 260 },
                new ColumnHeader { Text = "Type", Width = 120 },
                new ColumnHeader { Text = "Container", Width = 300 },
                new ColumnHeader { Text = "Resolved", Width = 90 },
            ]);
        }
        _mapInfoList.Columns.AddRange([
            new ColumnHeader { Text = "Field", Width = 200 },
            new ColumnHeader { Text = "Value", Width = 840 },
        ]);
        var detailsPage = new TabPage("Details");
        detailsPage.Controls.Add(_detailList);
        var dependenciesPage = new TabPage("Dependencies");
        dependenciesPage.Controls.Add(_dependencyList);
        var referencedPage = new TabPage("Referenced By");
        referencedPage.Controls.Add(_referencedByList);
        var infoPage = new TabPage("Map Info");
        infoPage.Controls.Add(_mapInfoList);
        _detailsTabs.Controls.AddRange([detailsPage, dependenciesPage, referencedPage, infoPage]);

        _rightSplit.Panel1.Controls.Add(_objectList);
        _rightSplit.Panel2.Controls.Add(_detailsTabs);
        _mainSplit.Panel1.Controls.Add(_leftTabs);
        _mainSplit.Panel2.Controls.Add(_rightSplit);

        _progressBar = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Style = ProgressBarStyle.Continuous,
            Minimum = 0,
            Maximum = 1,
            Margin = new Padding(0, 2, 8, 2),
        };
        _progressLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = string.Empty,
            Margin = new Padding(0, 0, 8, 0),
        };
        _cancelButton = new Button
        {
            Dock = DockStyle.Fill,
            Text = "Cancel",
            AutoSize = true,
            Visible = false,
        };
        _cancelButton.Click += (_, _) => _operation?.Cancel();
        _progressPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 28,
            Visible = false,
            ColumnCount = 3,
            RowCount = 1,
            Padding = new Padding(2, 2, 2, 2),
        };
        _progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        _progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _progressPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _progressPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _progressPanel.Controls.Add(_progressBar, 0, 0);
        _progressPanel.Controls.Add(_progressLabel, 1, 0);
        _progressPanel.Controls.Add(_cancelButton, 2, 0);

        _statusLabel = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft, Text = "Open or build a map." };
        _selectionLabel = new ToolStripStatusLabel { Text = string.Empty };
        _statusStrip = new StatusStrip { BackColor = SystemColors.MenuBar };
        _statusStrip.Items.Add(_statusLabel);
        _statusStrip.Items.Add(_selectionLabel);

        Controls.Add(_mainSplit);
        Controls.Add(_progressPanel);
        Controls.Add(_statusStrip);
        Controls.Add(_toolbar);
        Controls.Add(_menu);
        ResumeLayout(true);
        _searchTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); ReloadQuery(); };
    }

    private ToolStripMenuItem BuildFileMenu()
    {
        var file = new ToolStripMenuItem("File");
        var open = new ToolStripMenuItem("Open Map...", null, (_, _) => OnOpenMap());
        var build = new ToolStripMenuItem("Build Map...", null, (_, _) => OnBuildMap());
        var locate = new ToolStripMenuItem("Locate Sources...", null, (_, _) => OnLocateSources());
        var export = new ToolStripMenuItem("Export Selected...", null, (_, _) => OnExportSelected());
        var exportDeps = new ToolStripMenuItem("Export Selected With Dependencies...", null,
            (_, _) => OnExportSelectedWithDependencies());
        var exit = new ToolStripMenuItem("Exit", null, (_, _) => Close());
        file.DropDownItems.AddRange([
            open, build, locate, new ToolStripSeparator(), export, exportDeps,
            new ToolStripSeparator(), exit,
        ]);
        return file;
    }

    private ToolStripMenuItem BuildViewMenu()
    {
        var view = new ToolStripMenuItem("View");
        var orphans = new ToolStripMenuItem("Show only orphan assets") { CheckOnClick = true };
        orphans.CheckedChanged += (_, _) =>
        {
            _filter = _filter with { OrphansOnly = orphans.Checked };
            ReloadQuery();
        };
        var duplicates = new ToolStripMenuItem("Show only duplicate hashes") { CheckOnClick = true };
        duplicates.CheckedChanged += (_, _) =>
        {
            _filter = _filter with { DuplicatesOnly = duplicates.Checked };
            ReloadQuery();
        };
        view.DropDownItems.AddRange([
            orphans,
            duplicates,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Refresh", null, (_, _) => ReloadQuery()),
            new ToolStripMenuItem("Validate Sources...", null, (_, _) => OnValidateSources()),
        ]);
        return view;
    }

    private ToolStripMenuItem BuildOptionsMenu()
    {
        var options = new ToolStripMenuItem("Options");
        var key = new ToolStripMenuItem("Select UnityCN Key...", null, (_, _) => OnSelectUnityCnKey());
        options.DropDownItems.Add(key);
        return options;
    }

    private ToolStripMenuItem BuildHelpMenu()
    {        var help = new ToolStripMenuItem("Help");
        help.DropDownItems.Add(new ToolStripMenuItem("About Map", null, (_, _) =>
            MessageBox.Show(this,
                "UnityAssetExplorer Map\nOffline asset snapshots with locators, hashes and a reference graph.\n\n" +
                "Map files contain metadata only: no keys and no asset payload bytes.",
                "About Map", MessageBoxButtons.OK, MessageBoxIcon.Information)));
        return help;
    }

    private static ToolStripButton ToolButton(string text, EventHandler handler)
    {
        var button = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text };
        button.Click += handler;
        return button;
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
}
