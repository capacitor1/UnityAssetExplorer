using System.Globalization;
using UnityAssetExplorer.App.Settings;
using UnityAssetExplorer.App.Ui;
using UnityAssetExplorer.Core.Assets.Texture2D;
using UnityAssetExplorer.Core.Assets.Texture3D;
using UnityAssetExplorer.Core.Export;
using UnityAssetExplorer.Core.IO.Cache;

namespace UnityAssetExplorer.App.Dialogs;

/// <summary>
/// Only existing Core options are exposed. Labels stay short; the full explanation lives in a
/// tooltip with explicit semantic line breaks so the page remains compact. Routing values are
/// policies, never data quotas.
/// </summary>
internal sealed class ExportOptionsDialog : Form
{
    private static readonly ExportLayout[] LayoutValues =
        [ExportLayout.ByTypeName, ExportLayout.ByContainerPath, ExportLayout.BySourceFileName, ExportLayout.Flat];

    private readonly ComboBox _layout = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _restore = new() { Text = AppI18n.T("app.options.restoreTextSuffix"), AutoSize = true };
    private readonly CheckBox _autoMemory = new() { Text = AppI18n.T("app.options.autoReclaim"), AutoSize = true };
    private readonly CheckBox _aggressiveMemory = new() { Text = AppI18n.T("app.options.trimWorkingSet"), AutoSize = true };
    private readonly CheckBox _bind = new() { Text = AppI18n.T("app.options.bindAnimationClip"), AutoSize = true };
    private readonly ComboBox _modelTextures = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _animatorFormat = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _audioWav = new() { Text = AppI18n.T("app.options.convertWav"), AutoSize = true };
    private readonly ComboBox _bcDecoder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly ComboBox _texture3dFormat = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly CheckBox _hdr = new() { Text = AppI18n.T("app.options.preserveHdr"), AutoSize = true };
    private readonly TextBox _parallel = Field();
    private readonly TextBox _assemblies = Field();
    private readonly TextBox _root = Field();
    private readonly TextBox _blockSize = Field();
    private readonly TextBox _readStreams = Field();
    private readonly TextBox _writeLanes = Field();
    private readonly ToolTip _tips = new()
    {
        AutoPopDelay = 20000,
        InitialDelay = 350,
        ReshowDelay = 100,
        ShowAlways = true,
    };
    private readonly AppSettings _settings;

    public ExportOptionsDialog(AppSettings settings)
    {
        _settings = settings;
        Icon = AppIcon.Value;
        Text = AppI18n.T("app.options.title");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(780, 640);
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 2 };
        panel.RowStyles.Add(new(SizeType.Percent, 100)); panel.RowStyles.Add(new(SizeType.AutoSize));
        _layout.Items.AddRange([
            AppI18n.T("export.layout.byType"),
            AppI18n.T("export.layout.byContainer"),
            AppI18n.T("export.layout.bySource"),
            AppI18n.T("export.layout.flat"),
        ]);
        _modelTextures.Items.AddRange([
            AppI18n.T("app.options.texturesExternal"),
            AppI18n.T("app.options.texturesEmbedded"),
        ]);
        _animatorFormat.Items.AddRange([
            AppI18n.T("app.options.animatorGltf"),
            AppI18n.T("app.options.animatorFbx"),
        ]);
        _bcDecoder.Items.AddRange([
            AppI18n.T("app.options.bcBuiltIn"),
            AppI18n.T("app.options.bcAssetRipper"),
        ]);
        _texture3dFormat.Items.AddRange([
            AppI18n.T("app.options.texture3dDds"),
            AppI18n.T("app.options.texture3dKtx2"),
        ]);

        var general = Group(AppI18n.T("app.options.group.general"));
        AddRow(general, AppI18n.T("common.grouping"), _layout, AppI18n.T("app.options.tip.grouping"));
        AddRow(general, AppI18n.T("common.parallelism"), _parallel, AppI18n.T("app.options.tip.parallelism"));
        AddRow(general, AppI18n.T("app.options.managedDir"), PathField(_assemblies, AppI18n.T("app.options.selectManagedFolder")),
            AppI18n.T("app.options.tip.managedDir"));
        AddRow(general, string.Empty, _restore, AppI18n.T("app.options.tip.restore"));

        var memory = Group(AppI18n.T("app.options.group.memory"));
        AddCheckPair(memory, _autoMemory, _aggressiveMemory,
            AppI18n.T("app.options.tip.autoReclaim"),
            AppI18n.T("app.options.tip.aggressiveReclaim"));

        var models = Group(AppI18n.T("app.options.group.models"));
        AddPairRow(models, AppI18n.T("app.options.animatorFormat"), _animatorFormat,
            AppI18n.T("app.options.glbTextures"), _modelTextures,
            AppI18n.T("app.options.tip.animatorFormat"),
            AppI18n.T("app.options.tip.glbTextures"));
        AddCheckPair(models, _bind, null, AppI18n.T("app.options.tip.bindClips"), null);

        var audio = Group(AppI18n.T("app.options.group.audio"));
        AddCheckPair(audio, _audioWav, null, AppI18n.T("app.options.tip.audioWav"), null);

        var textures = Group(AppI18n.T("app.options.group.textures"));
        var textureRows = AlignedRows(textures);
        AddAlignedRow(textureRows, AppI18n.T("app.options.bcBackend"), _bcDecoder, string.Empty, _hdr,
            AppI18n.T("app.options.tip.bcBackend"),
            AppI18n.T("app.options.tip.hdr"));
        AddAlignedRow(textureRows, AppI18n.T("app.options.texture3dFormat"), _texture3dFormat, string.Empty, null,
            AppI18n.T("app.options.tip.texture3dFormat"),
            null);

        var cacheGeneral = Group(AppI18n.T("app.options.group.general"));
        AddRow(cacheGeneral, AppI18n.T("app.options.directory"),
            PathField(_root, AppI18n.T("app.options.selectCacheDirectory")),
            AppI18n.T("app.options.tip.cacheDirectory"));

        var vfs = Group(AppI18n.T("app.options.group.vfs"));
        AddRow(vfs, AppI18n.T("app.options.blockRollover"), _blockSize,
            AppI18n.T("app.options.tip.blockRollover"));
        AddRow(vfs, AppI18n.T("app.options.readStreams"), _readStreams,
            AppI18n.T("app.options.tip.readStreams"));
        AddRow(vfs, AppI18n.T("app.options.writeLanes"), _writeLanes,
            AppI18n.T("app.options.tip.writeLanes"));

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(Page(AppI18n.T("app.options.tab.general"), Stack(general, memory)));
        tabs.TabPages.Add(Page(AppI18n.T("app.options.tab.export"), Stack(models, audio, textures)));
        tabs.TabPages.Add(Page(AppI18n.T("app.options.tab.cache"), Stack(cacheGeneral, vfs)));
        panel.Controls.Add(tabs, 0, 0);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = AppI18n.T("common.cancel"), DialogResult = DialogResult.Cancel, AutoSize = true };
        var ok = new Button { Text = AppI18n.T("common.ok"), AutoSize = true }; ok.Click += (_, _) => Apply();
        var defaults = new Button { Text = AppI18n.T("common.resetDefaults"), AutoSize = true }; defaults.Click += (_, _) => LoadValues(new());
        buttons.Controls.AddRange([cancel, ok, defaults]); panel.Controls.Add(buttons, 0, 1);
        AcceptButton = ok; CancelButton = cancel;
        Controls.Add(panel); LoadValues(settings);
    }

    private static TextBox Field() => new() { Dock = DockStyle.Fill, Font = UiFonts.Mono };
    private static TabPage Page(string title, Control content)
    {
        var page = new TabPage(title) { Padding = new Padding(8), AutoScroll = true };
        content.Dock = DockStyle.Top;
        content.AutoSize = true;
        page.Controls.Add(content);
        return page;
    }
    private static TableLayoutPanel Stack(params Control[] groups)
    {
        var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1 };
        stack.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (var i = 0; i < groups.Length; i++)
        {
            var row = stack.RowCount++;
            stack.RowStyles.Add(new(SizeType.AutoSize));
            groups[i].Margin = new Padding(0, 0, 0, i == groups.Length - 1 ? 0 : 6);
            stack.Controls.Add(groups[i], 0, row);
        }
        return stack;
    }
    private static GroupBox Group(string title)
    {
        var group = new GroupBox { Text = title, Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
        table.ColumnStyles.Add(new(SizeType.AutoSize)); table.ColumnStyles.Add(new(SizeType.Percent, 100));
        group.Controls.Add(table); return group;
    }
    private void AddRow(GroupBox group, string label, Control control, string tip)
    {
        var table = (TableLayoutPanel)group.Controls[0];
        var row = table.RowCount++;
        table.RowStyles.Add(new(SizeType.AutoSize));
        var caption = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 8, 3) };
        control.Margin = new Padding(0, 1, 0, 1);
        table.Controls.Add(caption, 0, row);
        table.Controls.Add(control, 1, row);
        _tips.SetToolTip(caption, tip);
        _tips.SetToolTip(control, tip);
    }
    private void AddCheckPair(GroupBox group, CheckBox first, CheckBox? second, string firstTip, string? secondTip)
    {
        var table = (TableLayoutPanel)group.Controls[0];
        var row = table.RowCount++;
        table.RowStyles.Add(new(SizeType.AutoSize));
        var pair = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = new Padding(0),
        };
        first.Margin = new Padding(0, 1, 28, 1);
        pair.Controls.Add(first);
        _tips.SetToolTip(first, firstTip);
        if (second is not null)
        {
            second.Margin = new Padding(0, 1, 0, 1);
            pair.Controls.Add(second);
            if (secondTip is not null) _tips.SetToolTip(second, secondTip);
        }

        table.Controls.Add(pair, 0, row);
        table.SetColumnSpan(pair, 2);
    }
    private void AddPairRow(GroupBox group, string label1, Control control1,
        string label2, Control control2, string firstTip, string secondTip)
    {
        var table = (TableLayoutPanel)group.Controls[0];
        var row = table.RowCount++;
        table.RowStyles.Add(new(SizeType.AutoSize));
        var pair = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0),
        };
        pair.ColumnStyles.Add(new(SizeType.AutoSize));
        pair.ColumnStyles.Add(new(SizeType.Percent, 50));
        pair.ColumnStyles.Add(new(SizeType.AutoSize));
        pair.ColumnStyles.Add(new(SizeType.Percent, 50));
        pair.RowStyles.Add(new(SizeType.AutoSize));
        var caption1 = new Label { Text = label1, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 8, 3) };
        var caption2 = new Label { Text = label2, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 3, 8, 3) };
        control1.Margin = new Padding(0, 1, 0, 1);
        control2.Margin = new Padding(0, 1, 0, 1);
        pair.Controls.Add(caption1, 0, 0);
        pair.Controls.Add(control1, 1, 0);
        pair.Controls.Add(caption2, 2, 0);
        pair.Controls.Add(control2, 3, 0);
        table.Controls.Add(pair, 0, row);
        table.SetColumnSpan(pair, 2);
        _tips.SetToolTip(caption1, firstTip);
        _tips.SetToolTip(control1, firstTip);
        if (label2.Length > 0) _tips.SetToolTip(caption2, secondTip);
        _tips.SetToolTip(control2, secondTip);
    }

    /// <summary>
    /// A shared four-column row table: both value columns get the same width, so controls in
    /// different rows line up even when their labels differ.
    /// </summary>
    private static TableLayoutPanel AlignedRows(GroupBox group)
    {
        var outer = (TableLayoutPanel)group.Controls[0];
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            Margin = new Padding(0),
        };
        table.ColumnStyles.Add(new(SizeType.AutoSize));
        table.ColumnStyles.Add(new(SizeType.Percent, 50));
        table.ColumnStyles.Add(new(SizeType.AutoSize));
        table.ColumnStyles.Add(new(SizeType.Percent, 50));
        var row = outer.RowCount++;
        outer.RowStyles.Add(new(SizeType.AutoSize));
        outer.Controls.Add(table, 0, row);
        outer.SetColumnSpan(table, 2);
        return table;
    }

    private void AddAlignedRow(TableLayoutPanel table, string label1, Control control1, string label2,
        Control? control2, string firstTip, string? secondTip)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new(SizeType.AutoSize));
        var caption1 = new Label { Text = label1, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 8, 3) };
        control1.Margin = new Padding(0, 1, 0, 1);
        table.Controls.Add(caption1, 0, row);
        table.Controls.Add(control1, 1, row);
        _tips.SetToolTip(caption1, firstTip);
        _tips.SetToolTip(control1, firstTip);

        // Keep the second label column present even without a second control so the first
        // control keeps exactly the same width in every row of this table.
        var caption2 = new Label { Text = label2, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(12, 3, 8, 3) };
        table.Controls.Add(caption2, 2, row);
        if (control2 is null) return;
        control2.Margin = new Padding(0, 1, 0, 1);
        table.Controls.Add(control2, 3, row);
        if (label2.Length > 0) _tips.SetToolTip(caption2, secondTip);
        _tips.SetToolTip(control2, secondTip);
    }

    private TableLayoutPanel PathField(TextBox text, string title)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
        };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new(SizeType.AutoSize));
        panel.RowStyles.Add(new(SizeType.AutoSize));
        text.Dock = DockStyle.Fill;
        text.Margin = new Padding(0, 0, 6, 0);
        var browse = new Button { Text = AppI18n.T("common.browse"), Dock = DockStyle.Fill, AutoSize = false, Width = 78, Margin = new Padding(0) };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                SelectedPath = text.Text,
                ShowNewFolderButton = true,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) text.Text = dialog.SelectedPath;
        };
        panel.Controls.Add(text, 0, 0);
        panel.Controls.Add(browse, 1, 0);
        return panel;
    }

    private void LoadValues(AppSettings settings)
    {
        _layout.SelectedIndex = Array.IndexOf(LayoutValues, settings.Layout);
        if (_layout.SelectedIndex < 0) _layout.SelectedIndex = 0;
        _restore.Checked = settings.RestoreTextAssetExtension;
        _autoMemory.Checked = settings.AutoMemoryReclaim;
        _aggressiveMemory.Checked = settings.AggressiveMemoryReclaim;
        _parallel.Text = settings.MaxDegreeOfParallelism.ToString(CultureInfo.InvariantCulture);
        _assemblies.Text = settings.AssemblyDirectory ?? string.Empty;
        _bind.Checked = settings.BindAnimatorAnimationClips;
        _modelTextures.SelectedIndex = settings.ModelTextureStorage == ModelTextureStorage.Embedded ? 1 : 0;
        _animatorFormat.SelectedIndex = settings.AnimatorExportFormat == AnimatorExportFormat.FbxBinary ? 1 : 0;
        _audioWav.Checked = settings.AudioClipExportFormat == AudioClipExportFormat.Wav;
        _bcDecoder.SelectedIndex = settings.BcDecoder == BcDecoderBackend.AssetRipper ? 1 : 0;
        _texture3dFormat.SelectedIndex = settings.Texture3DExportFormat == Texture3DExportFormat.Ktx2 ? 1 : 0;
        _hdr.Checked = settings.PreserveHdrTextures;
        _root.Text = settings.Cache.Root;
        _blockSize.Text = settings.Cache.DiskBlockRolloverSize.ToString(CultureInfo.InvariantCulture);
        _readStreams.Text = settings.Cache.ReadStreamCount.ToString(CultureInfo.InvariantCulture);
        _writeLanes.Text = settings.Cache.WriteLaneCount.ToString(CultureInfo.InvariantCulture);
    }
    private static long RoutingValue(TextBox text)
    {
        if (!long.TryParse(text.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0)
            throw new ArgumentException(AppI18n.T("app.options.error.byteCount"));
        return value;
    }
    private void Apply()
    {
        try
        {
            if (!int.TryParse(_parallel.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parallelism) ||
                (parallelism <= 0 && parallelism != -1))
                throw new ArgumentException(AppI18n.T("app.options.error.parallelism"));
            if (string.IsNullOrWhiteSpace(_root.Text)) throw new ArgumentException(AppI18n.T("app.options.error.cacheDir"));
            if (!int.TryParse(_readStreams.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var readStreams) ||
                readStreams < 0)
                throw new ArgumentException(AppI18n.T("app.options.error.readStreams"));
            if (!int.TryParse(_writeLanes.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var writeLanes) || writeLanes <= 0)
                throw new ArgumentException(AppI18n.T("app.options.error.writeLanes"));
            var cache = new CacheOptions
            {
                Root = Path.GetFullPath(_root.Text.Trim()),
                DiskBlockRolloverSize = RoutingValue(_blockSize),
                ReadStreamCount = readStreams,
                WriteLaneCount = writeLanes,
            };
            if (cache.DiskBlockRolloverSize == 0) throw new ArgumentException(AppI18n.T("app.options.error.rollover"));
            if (_layout.SelectedIndex < 0) throw new ArgumentException(AppI18n.T("app.options.error.grouping"));
            _settings.Layout = LayoutValues[_layout.SelectedIndex];
            _settings.RestoreTextAssetExtension = _restore.Checked; _settings.MaxDegreeOfParallelism = parallelism;
            _settings.AutoMemoryReclaim = _autoMemory.Checked;
            _settings.AggressiveMemoryReclaim = _aggressiveMemory.Checked;
            _settings.AssemblyDirectory = string.IsNullOrWhiteSpace(_assemblies.Text) ? null : _assemblies.Text.Trim();
            _settings.BindAnimatorAnimationClips = _bind.Checked; _settings.Cache = cache;
            _settings.ModelTextureStorage = _modelTextures.SelectedIndex == 1
                ? ModelTextureStorage.Embedded : ModelTextureStorage.External;
            _settings.AnimatorExportFormat = _animatorFormat.SelectedIndex == 1
                ? AnimatorExportFormat.FbxBinary : AnimatorExportFormat.Gltf;
            _settings.AudioClipExportFormat = _audioWav.Checked
                ? AudioClipExportFormat.Wav : AudioClipExportFormat.OriginalPayload;
            _settings.BcDecoder = _bcDecoder.SelectedIndex == 1
                ? BcDecoderBackend.AssetRipper : BcDecoderBackend.BuiltIn;
            _settings.Texture3DExportFormat = _texture3dFormat.SelectedIndex == 1
                ? Texture3DExportFormat.Ktx2 : Texture3DExportFormat.Dds;
            _settings.PreserveHdrTextures = _hdr.Checked;
            DialogResult = DialogResult.OK; Close();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}
